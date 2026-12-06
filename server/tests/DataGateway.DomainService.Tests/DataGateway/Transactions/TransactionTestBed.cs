using System.Net;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.DataSources;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
using Moq;
using StackExchange.Redis;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Transactions;

/// <summary>
/// A real <see cref="GqlDbRepository"/> (tenant route = the Blocks database <see cref="Db"/>, switchable to a custom
/// source), a real engine whose after-write work lands in <see cref="Queue"/>, and <see cref="MongoGatewayTransactions"/>
/// with a fault-injecting session factory and an instant back-off.
/// </summary>
internal sealed class TransactionTestBed
{
    public const string Tenant = "tx-tenant";
    public const string Collection = "Persons";

    private readonly Mock<ICacheClient> _cache = new();

    public TransactionTestBed(IMongoDatabase db, IDataSourceTopologyProbe? probe = null)
    {
        Db = db;
        SetContext(userId: "u1", tenantId: Tenant);
        BlocksTestContext.Set(userId: "u1", tenantId: Tenant);
        RequestContextAccessor.Current = new RequestContext { TenantId = Tenant };

        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase()).Returns(db);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(db);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>())).Returns(db);
        _cache.Setup(c => c.GetHashValueAsync(It.IsAny<string>())).ReturnsAsync(Array.Empty<HashEntry>());
        var store = new Mock<IDataSourceConfigStore>();
        store.Setup(x => x.LoadAsync(It.IsAny<string>())).ReturnsAsync(new DataSourceRoute(false, "seed-secret", "default", "1"));
        Repository = new GqlDbRepository(provider.Object, _cache.Object, ClientCache.Object, store.Object);
        Probe = probe ?? new DataSourceTopologyProbe();
        Publisher.Setup(p => p.PublishAsync(It.IsAny<SchemaDefinitionExtended>(), It.IsAny<DataChangeOperation>(), It.IsAny<List<BsonDocument>?>(), It.IsAny<List<UpdatedDocument>?>()))
            .Callback((SchemaDefinitionExtended _, DataChangeOperation op, List<BsonDocument>? docs, List<UpdatedDocument>? updated) =>
                Published.Add($"{op}:{docs?.Count ?? updated?.Count ?? 0}"))
            .Returns(Task.CompletedTask);
        Publisher.Setup(p => p.PublishInChunksAsync(It.IsAny<SchemaDefinitionExtended>(), It.IsAny<DataChangeOperation>(), It.IsAny<IReadOnlyList<BsonDocument>>()))
            .Callback((SchemaDefinitionExtended _, DataChangeOperation op, IReadOnlyList<BsonDocument> docs) => Published.Add($"{op}-chunks:{docs.Count}"))
            .Returns(Task.CompletedTask);
        Transactions = new MongoGatewayTransactions(Repository, Probe, Queue, NullLogger.Instance, Sessions, attempt =>
        {
            BackOffs.Add(attempt);
            return Task.CompletedTask;
        });
    }

    public IMongoDatabase Db { get; }
    public GqlDbRepository Repository { get; }
    public Mock<IDataSourceClientCache> ClientCache { get; } = new();
    public IDataSourceTopologyProbe Probe { get; }
    public RecordingQueue Queue { get; } = new();
    public Mock<IDataChangeEventPublisher> Publisher { get; } = new();
    public List<string> Published { get; } = new();
    public FaultySessionFactory Sessions { get; } = new();
    public List<int> BackOffs { get; } = new();
    public MongoGatewayTransactions Transactions { get; }

    public MongoGatewayDataEngine Engine(IGqlDbRepository? repository = null) =>
        new(repository ?? Repository, Resolver(), Principals(), NullLogger.Instance, eventPublisher: Publisher.Object, afterWrite: Queue);

    /// <summary>The tenant now uses a custom data source served by <paramref name="custom"/>.</summary>
    public void SwitchToCustom(IMongoDatabase custom)
    {
        _cache.Setup(c => c.GetHashValueAsync(Tenant)).ReturnsAsync(new[]
        {
            new HashEntry(GqlDbRepository.HashFieldSecretId, "0123456789abcdef0123456789abcdef"),
            new HashEntry(GqlDbRepository.HashFieldDatabaseName, custom.DatabaseNamespace.DatabaseName),
            new HashEntry(GqlDbRepository.HashFieldConnectionType, GqlDbRepository.ConnectionTypeCustom),
            new HashEntry(GqlDbRepository.HashFieldVersion, "2"),
        });
        ClientCache.Setup(c => c.GetAsync(Tenant, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(custom);
    }

    public static SchemaDefinitionExtended PersonSchema() =>
        Schema(fields: new() { Field("ItemId"), Field("Name"), Field("Tag") });

    public static EntityModel Person() => new(PersonSchema(), null);

    public static InsertCommand Insert(string name, string? id = null) =>
        new("insertPerson", new Lazy<Dictionary<string, object?>>(() =>
        {
            var record = new Dictionary<string, object?> { ["Name"] = name };
            if (id is not null)
                record["_id"] = id;
            return record;
        }));

    public static WhereNode Where(string field, string value) =>
        new(new Dictionary<string, object?> { [field] = new Dictionary<string, object?> { ["eq"] = value } });

    public IMongoCollection<BsonDocument> Coll(string name = Collection) => Db.GetCollection<BsonDocument>(name);

    public long Count(string name = Collection) => Coll(name).CountDocuments(FilterDefinition<BsonDocument>.Empty);

    public Task SeedAsync(int count, string tag) =>
        Coll().InsertManyAsync(Enumerable.Range(0, count)
            .Select(i => new BsonDocument { { "_id", $"{tag}-{i}" }, { "Name", "n" + i }, { "Tag", tag } }));

    /// <summary>A server error as the driver raises it, with the given labels.</summary>
    public static MongoCommandException CommandError(int code, string codeName, params string[] labels)
    {
        var connection = new ConnectionId(new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017)));
        var error = new MongoCommandException(connection, "Command failed (test).", new BsonDocument("commitTransaction", 1),
            new BsonDocument { { "ok", 0 }, { "code", code }, { "codeName", codeName } });
        foreach (var label in labels)
            error.AddErrorLabel(label);
        return error;
    }

    /// <summary>A write error as the driver raises it (a <see cref="WriteError"/> carries a code but no code name).</summary>
    public static MongoWriteException WriteFailure(int code, string message = "Write failed (test).")
    {
        var connection = new ConnectionId(new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017)));
        var writeError = (WriteError)Activator.CreateInstance(
            typeof(WriteError), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null,
            [ServerErrorCategory.Uncategorized, code, message, null], null)!;
        return new MongoWriteException(connection, writeError, null, null);
    }
}

/// <summary>Records the after-write work instead of running it; <see cref="RunAllAsync"/> runs it in order.</summary>
internal sealed class RecordingQueue : IAfterWriteQueue
{
    public List<Func<Task>> Items { get; } = new();

    public Task<bool> EnqueueAsync(Func<Task> work)
    {
        Items.Add(work);
        return Task.FromResult(true);
    }

    public async Task RunAllAsync()
    {
        foreach (var item in Items)
            await item();
    }
}

/// <summary>Driver sessions whose commit can be made to fail (by call number, 1-based, across all sessions).</summary>
internal sealed class FaultySessionFactory : IGatewayTransactionSessionFactory
{
    public Func<int, Exception?>? CommitFault { get; set; }
    public int CommitCalls { get; private set; }
    public int AbortCalls { get; private set; }
    public int Sessions { get; private set; }

    public async Task<IGatewayTransactionSession> StartAsync(IMongoClient client, CancellationToken cancellationToken)
    {
        Sessions++;
        return new Session(this, await DriverTransactionSessionFactory.Instance.StartAsync(client, cancellationToken));
    }

    private sealed class Session(FaultySessionFactory owner, IGatewayTransactionSession inner) : IGatewayTransactionSession
    {
        public IClientSessionHandle Handle => inner.Handle;

        public void StartTransaction(TransactionOptions options) => inner.StartTransaction(options);

        public Task CommitTransactionAsync(CancellationToken cancellationToken)
        {
            owner.CommitCalls++;
            var fault = owner.CommitFault?.Invoke(owner.CommitCalls);
            return fault is null ? inner.CommitTransactionAsync(cancellationToken) : Task.FromException(fault);
        }

        public Task AbortTransactionAsync(CancellationToken cancellationToken)
        {
            owner.AbortCalls++;
            return inner.AbortTransactionAsync(cancellationToken);
        }

        public void Dispose() => inner.Dispose();
    }
}
