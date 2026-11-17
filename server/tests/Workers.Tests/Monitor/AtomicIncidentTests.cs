using Blocks.Genesis;
using Blocks.Genesis.Entities.Monitor;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Monitor.DomainService.Health.Services;
using Monitor.DomainService.Tests.Utilities;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Workers.Tests.MonitorHost;

/// <summary>
/// "No ping received" creates at most one open incident per heartbeat, even when two creates race (on a real Mongo:
/// EphemeralMongo). No unique index is added: the collection is shared with the old service while it runs.
/// </summary>
public sealed class AtomicIncidentTests : IDisposable
{
    private readonly IMongoDatabase _database =
        new MongoClient(MongoIntegrationFixture.ConnectionString).GetDatabase("incidents_" + Guid.NewGuid().ToString("N")[..12]);

    /// <summary>Pass-through access whose insert check takes a while: it widens the gap between "no open incident"
    /// and the write, where two unguarded creates both insert.</summary>
    private sealed class SlowInsertCheck : Monitor.DomainService.Shared.DataAccess.IMonitorDataAccess
    {
        private static readonly PassThroughMonitorDataAccess Inner = PassThroughMonitorDataAccess.Instance;

        public Task<Monitor.DomainService.Shared.DataAccess.ReadScope<T>> ReadAsync<T>(string schema, FilterDefinition<T> filter, string callSite, string? tenantId = null, bool useProjection = true) =>
            Inner.ReadAsync(schema, filter, callSite, tenantId, useProjection);

        public Task<FilterDefinition<T>?> EditFilterAsync<T>(string schema, FilterDefinition<T> filter, string callSite, string? tenantId = null) =>
            Inner.EditFilterAsync(schema, filter, callSite, tenantId);

        public Task<FilterDefinition<T>?> DeleteFilterAsync<T>(string schema, FilterDefinition<T> filter, string callSite, string? tenantId = null) =>
            Inner.DeleteFilterAsync(schema, filter, callSite, tenantId);

        public async Task<bool> InsertAllowedAsync(string schema, string callSite, string? tenantId = null)
        {
            await Task.Delay(150);
            return true;
        }

        public Task<T> PrepareWriteAsync<T>(string schema, T entity, bool isInsert, string callSite, string? tenantId = null) =>
            Inner.PrepareWriteAsync(schema, entity, isInsert, callSite, tenantId);

        public Task<T> PrepareUpsertAsync<T>(string schema, T entity, IMongoCollection<T> collection, FilterDefinition<T> filter, string callSite, string? tenantId = null) =>
            Inner.PrepareUpsertAsync(schema, entity, collection, filter, callSite, tenantId);

        public Task<T> PrepareReplaceAsync<T>(string schema, T entity, IMongoCollection<T> collection, FilterDefinition<T> filter, string callSite, string? tenantId = null) =>
            Inner.PrepareReplaceAsync(schema, entity, collection, filter, callSite, tenantId);

        public Task CheckUpdateAsync<T>(string schema, UpdateDefinition<T> update, string callSite, string? tenantId = null) =>
            Inner.CheckUpdateAsync(schema, update, callSite, tenantId);
    }

    private HealthIncidentService Service()
    {
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>())).Returns(_database);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_database);
        var secret = Mock.Of<IBlocksSecret>(s => s.DatabaseConnectionString == "x" && s.RootDatabaseName == "y");
        var repo = new HealthConfigurationRepoService(NullLogger<HealthConfigurationRepoService>.Instance, provider.Object, secret, PassThroughMonitorDataAccess.Instance);
        // No alert services: the alerts after the insert fail and are logged; the incident row is what counts here.
        return new HealthIncidentService(NullLogger<HealthIncidentService>.Instance, provider.Object, repo, null!, null!, secret, new SlowInsertCheck());
    }

    private static MonitorConfiguration Heartbeat(string id) => new()
    {
        ItemId = id, Name = id, Url = "http://" + id, IsActive = true, IntervalInSeconds = 60, GracePeriodInSeconds = 10,
        MonitorConfigurationType = MonitorConfigurationTypes.InboundPing,
    };

    private Task<long> OpenIncidents(string monitorId) =>
        _database.GetCollection<BsonDocument>("MonitorIncidents").CountDocumentsAsync(
            new BsonDocument { { "MonitorId", monitorId }, { "IsResolved", false } });

    [Fact]
    public async Task Concurrent_creates_for_one_monitor_give_one_incident()
    {
        var config = Heartbeat("race");

        // Two replicas' worth (separate service instances) and several calls each, all at once.
        var services = new[] { Service(), Service() };
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => services[i % 2].CreateIncidentAsync(config))));

        (await OpenIncidents("race")).Should().Be(1);
    }

    [Fact]
    public async Task A_second_check_with_an_open_incident_inserts_nothing()
    {
        var config = Heartbeat("repeat");
        var service = Service();

        await service.CreateIncidentAsync(config);
        var first = await _database.GetCollection<BsonDocument>("MonitorIncidents").Find(new BsonDocument("MonitorId", "repeat")).SingleAsync();
        await service.CreateIncidentAsync(config);

        var all = await _database.GetCollection<BsonDocument>("MonitorIncidents").Find(new BsonDocument("MonitorId", "repeat")).ToListAsync();
        all.Should().ContainSingle();
        all[0]["_id"].Should().Be(first["_id"]);
        all[0]["FailureReason"].AsString.Should().Be("No ping received");
    }

    [Fact]
    public async Task A_resolved_incident_does_not_block_the_next_outage()
    {
        var config = Heartbeat("again");
        var incidents = _database.GetCollection<BsonDocument>("MonitorIncidents");
        await incidents.InsertOneAsync(new BsonDocument { { "_id", "old" }, { "MonitorId", "again" }, { "IsResolved", true } });

        await Service().CreateIncidentAsync(config);

        (await OpenIncidents("again")).Should().Be(1);
        (await incidents.CountDocumentsAsync(new BsonDocument("MonitorId", "again"))).Should().Be(2);
    }

    public void Dispose() => _database.Client.DropDatabase(_database.DatabaseNamespace.DatabaseName);
}
