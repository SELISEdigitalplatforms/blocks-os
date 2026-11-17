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

        /// <summary>Runs inside the delay, after the service has seen no open incident and before its write.</summary>
        public Func<Task>? DuringDelay { get; init; }

        public async Task<bool> InsertAllowedAsync(string schema, string callSite, string? tenantId = null)
        {
            await Task.Delay(75);
            if (DuringDelay is not null) await DuringDelay();
            await Task.Delay(75);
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

    private HealthIncidentService Service(SlowInsertCheck? access = null, Microsoft.Extensions.Logging.ILogger<HealthIncidentService>? logger = null)
    {
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>())).Returns(_database);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_database);
        var secret = Mock.Of<IBlocksSecret>(s => s.DatabaseConnectionString == "x" && s.RootDatabaseName == "y");
        var repo = new HealthConfigurationRepoService(NullLogger<HealthConfigurationRepoService>.Instance, provider.Object, secret, PassThroughMonitorDataAccess.Instance);
        // No alert services: the alerts after the insert fail and are logged; the incident row is what counts here.
        return new HealthIncidentService(logger ?? NullLogger<HealthIncidentService>.Instance, provider.Object, repo, null!, null!, secret, access ?? new SlowInsertCheck());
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

    /// <summary>
    /// The old service (still running until it is scaled to 0) inserts its open incident with a plain
    /// <c>InsertOneAsync</c> after this service has looked and found none. The upsert matches that row: no second open
    /// incident, and neither the configuration update nor the alerts run. A plain insert here would give two open
    /// incidents and mark the monitor down a second time.
    /// </summary>
    [Fact]
    public async Task An_open_incident_the_old_service_inserts_meanwhile_is_matched_not_duplicated()
    {
        var config = Heartbeat("old-raced");
        var configurations = _database.GetCollection<MonitorConfiguration>("MonitorConfigurations");
        var lastIncidentAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await configurations.InsertOneAsync(new MonitorConfiguration
        {
            ItemId = config.ItemId, Name = config.Name, Url = config.Url, IsActive = true, CurrentStatus = true,
            LastIncidentAt = lastIncidentAt, MonitorConfigurationType = MonitorConfigurationTypes.InboundPing,
        });
        var incidents = _database.GetCollection<MonitorIncident>("MonitorIncidents");
        var access = new SlowInsertCheck
        {
            // The old HealthIncidentService.CreateIncidentAsync: a whole MonitorIncident through InsertOneAsync.
            DuringDelay = () => incidents.InsertOneAsync(new MonitorIncident
            {
                ItemId = "old-service-row", MonitorId = config.ItemId, MonitorName = config.Name, MonitorUrl = config.Url,
                MonitorConfigurationType = config.MonitorConfigurationType, StartTime = DateTime.UtcNow, IsResolved = false,
                FailureReason = "No ping received",
            }),
        };
        var logger = new Mock<Microsoft.Extensions.Logging.ILogger<HealthIncidentService>>();

        await Service(access, logger.Object).CreateIncidentAsync(config);

        (await OpenIncidents("old-raced")).Should().Be(1);
        (await incidents.Find(i => i.MonitorId == "old-raced").SingleAsync()).ItemId.Should().Be("old-service-row");
        var stored = await configurations.Find(c => c.ItemId == config.ItemId).SingleAsync();
        stored.CurrentStatus.Should().BeTrue("the matched path does not mark the monitor down again");
        stored.LastIncidentAt.Should().Be(lastIncidentAt);
        // The alert services are null here: had the alerts run, their failure would be logged as an error.
        logger.Verify(l => l.Log(Microsoft.Extensions.Logging.LogLevel.Error, It.IsAny<Microsoft.Extensions.Logging.EventId>(),
            It.IsAny<It.IsAnyType>(), It.IsAny<Exception>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
    }

    public void Dispose() => _database.Client.DropDatabase(_database.DatabaseNamespace.DatabaseName);
}
