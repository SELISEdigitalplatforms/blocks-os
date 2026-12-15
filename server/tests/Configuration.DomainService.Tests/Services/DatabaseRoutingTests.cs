using Blocks.Genesis;
using Configuration.DomainService.Integration.Services;
using Identifier.DomainService.Entities;
using Identifier.DomainService.ManagedService.Services;
using Identifier.DomainService.Migration.Services;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Entities;
using Identifier.DomainService.Shared.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Blocks.TestSupport;
using Blocks.Genesis.Entities.Os;

namespace Configuration.DomainService.Tests.Services;

public class DatabaseRoutingTests
{
    [Fact]
    public async Task IntegrationRequests_UseConfiguredRootDatabase_EvenWhenImpersonating()
    {
        using var context = new BlocksTestContext(tenantId: "environment-dev", impersonated: true);
        var provider = new Mock<IDbContextProvider>(MockBehavior.Strict);
        var secret = new BlocksSecret { DatabaseConnectionString = "mongodb://main", RootDatabaseName = "custom-root" };
        var root = new Mock<IMongoDatabase>(MockBehavior.Strict);
        var requests = new Mock<IMongoCollection<IntegrationRequest>>(MockBehavior.Strict);
        provider.Setup(p => p.GetDatabase("mongodb://main", "custom-root", false)).Returns(root.Object);
        root.Setup(d => d.GetCollection<IntegrationRequest>("IntegrationRequests", null)).Returns(requests.Object);
        requests.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<IntegrationRequest>>(),
                It.IsAny<FindOptions<IntegrationRequest, IntegrationRequest>>(), default))
            .ReturnsAsync(Cursor(Array.Empty<IntegrationRequest>()));

        var repository = new IntegrationRequestRepository(provider.Object, secret);
        Assert.Null(await repository.GetByIdAsync("request-1"));

        provider.Verify(p => p.GetDatabase("mongodb://main", "custom-root", false), Times.Once);
        provider.Verify(p => p.GetDatabase("mongodb://main", "BlocksConfiguration", false), Times.Never);
        provider.Verify(p => p.GetDatabase(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ProjectProvisioning_KeepsRegistryAndTemplatesOnMain_AndWritesStoredPlacement()
    {
        using var context = new BlocksTestContext(tenantId: "unrelated-dev-caller");
        var provider = new Mock<IDbContextProvider>(MockBehavior.Strict);
        var secret = new BlocksSecret { DatabaseConnectionString = "mongodb://main", RootDatabaseName = "custom-root" };
        var root = new Mock<IMongoDatabase>(MockBehavior.Strict);
        var source = new Mock<IMongoDatabase>(MockBehavior.Strict);
        var target = new Mock<IMongoDatabase>(MockBehavior.Strict);
        var registry = new Mock<IMongoCollection<Tenant>>();
        var writes = new List<string>();
        provider.Setup(p => p.GetDatabase("mongodb://main", "custom-root", false)).Returns(root.Object);
        provider.Setup(p => p.GetDatabase("mongodb://main", "BlocksConfiguration", false)).Returns(source.Object);
        provider.Setup(p => p.GetDatabase("mongodb://other", "environment-db", false)).Returns(target.Object);
        root.Setup(d => d.GetCollection<Tenant>("Tenants", null)).Returns(registry.Object);
        source.Setup(d => d.GetCollection<BsonDocument>(It.IsAny<string>(), null))
            .Returns((string name, MongoCollectionSettings _) =>
            {
                var collection = new Mock<IMongoCollection<BsonDocument>>();
                collection.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<FindOptions<BsonDocument, BsonDocument>>(), default))
                    .ReturnsAsync(() => Cursor(name is "Roles" or "Permissions" or "StorageConfigurations"
                        ? new[] { new BsonDocument("_id", name) } : Array.Empty<BsonDocument>()));
                collection.Setup(c => c.Indexes).Returns(IndexManager(
                    new BsonDocument { { "name", "_id_" }, { "key", new BsonDocument("_id", 1) } },
                    new BsonDocument { { "name", "blk_roles_slug" }, { "key", new BsonDocument("Slug", 1) } }));
                return collection.Object;
            });
        // Seed schema step: the seed is read on main, collections and indexes land on the stored placement.
        source.Setup(d => d.ListCollectionsAsync(It.IsAny<ListCollectionsOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(new[] { new BsonDocument { { "name", "Roles" }, { "type", "collection" } } }));
        target.Setup(d => d.ListCollectionNamesAsync(It.IsAny<ListCollectionNamesOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(Array.Empty<string>()));
        target.Setup(d => d.CreateCollectionAsync("Roles", It.IsAny<CreateCollectionOptions>(), It.IsAny<CancellationToken>()))
            .Callback(() => { lock (writes) writes.Add("create:Roles"); }).Returns(Task.CompletedTask);
        target.Setup(d => d.RunCommandAsync(It.IsAny<Command<BsonDocument>>(), It.IsAny<ReadPreference>(), It.IsAny<CancellationToken>()))
            .Callback(() => { lock (writes) writes.Add("index:Roles"); }).ReturnsAsync(new BsonDocument("ok", 1));
        target.Setup(d => d.ListCollectionNames(It.IsAny<ListCollectionNamesOptions>(), default))
            .Returns(() => Cursor(Array.Empty<string>()));
        target.Setup(d => d.GetCollection<BsonDocument>(It.IsAny<string>(), null))
            .Returns((string name, MongoCollectionSettings _) =>
            {
                var collection = new Mock<IMongoCollection<BsonDocument>>();
                collection.Setup(c => c.InsertOneAsync(It.IsAny<BsonDocument>(), null, default))
                    .Callback(() => { lock (writes) writes.Add(name); }).Returns(Task.CompletedTask);
                collection.Setup(c => c.InsertManyAsync(It.IsAny<IEnumerable<BsonDocument>>(), null, default))
                    .Callback(() => { lock (writes) writes.Add(name); }).Returns(Task.CompletedTask);
                collection.Setup(c => c.Indexes).Returns(IndexManager(
                    new BsonDocument { { "name", "_id_" }, { "key", new BsonDocument("_id", 1) } }));
                return collection.Object;
            });
        // Key-value seed rows (built-in notification configs): read on main, written to the stored placement.
        var seedKeyValues = new Mock<IMongoCollection<KeyValueEntry>>();
        seedKeyValues.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<KeyValueEntry>>(), It.IsAny<FindOptions<KeyValueEntry, KeyValueEntry>>(), default))
            .ReturnsAsync(() => Cursor(new[] { new KeyValueEntry { Key = "notification-config:built-in" } }));
        source.Setup(d => d.GetCollection<KeyValueEntry>("KeyValueStores", null)).Returns(seedKeyValues.Object);
        var projectKeyValues = new Mock<IMongoCollection<KeyValueEntry>>();
        projectKeyValues.Setup(c => c.UpdateOneAsync(It.IsAny<FilterDefinition<KeyValueEntry>>(), It.IsAny<UpdateDefinition<KeyValueEntry>>(), It.IsAny<UpdateOptions>(), default))
            .Callback(() => { lock (writes) writes.Add("KeyValueStores"); })
            .ReturnsAsync(new UpdateResult.Acknowledged(0, 0, BsonValue.Create("new-row")));
        target.Setup(d => d.GetCollection<KeyValueEntry>("KeyValueStores", null)).Returns(projectKeyValues.Object);
        var encoding = new Mock<IEncodingService>();
        encoding.Setup(e => e.EncodeToBase26Async(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync("abc");
        var dataGatewayRoot = new Mock<IDataGatewayRootProvisioner>();
        var storageSeedCopier = new Mock<IStorageConfigurationSeedCopier>();
        var mailSeedCopier = new Mock<IMailConfigurationSeedCopier>();
        var repository = new ProjectRepository(provider.Object, new ConfigurationBuilder().Build(), secret, encoding.Object, dataGatewayRoot.Object, new Blocks.TestSupport.PassThroughBlocksDataAccess(), storageSeedCopier.Object, mailSeedCopier.Object, Blocks.TestSupport.TestTenantDbKeys.NoKey());
        var tenant = new Tenant
        {
            TenantId = "new-stg", TenantGroupId = "group", Environment = "stg", Name = "Placement test",
            DbConnectionString = "mongodb://other", DBName = "environment-db", CreatedBy = "creator",
            JwtTokenParameters = new JwtTokenParameters { PrivateCertificatePassword = "", IssueDate = DateTime.UtcNow }
        };

        // Repos are seeded before registry insertion; tenant-id lookup cannot be used yet.
        await repository.SaveRepoInfoAsync(tenant, [new Resource { ResourceId = "repo", Name = "Repo", Link = "https://example.com/repo" }]);
        await repository.InsertProjectAsync(tenant);
        await repository.CreateDefaultConfigurationAsync(new ProjectStatusTracer { ProjectId = tenant.TenantId }, tenant);

        dataGatewayRoot.Verify(r => r.EnsureAsync("new-stg", "creator"), Times.Once);
        Assert.Contains("Repos", writes);
        Assert.Contains("Roles", writes);
        Assert.Contains("Permissions", writes);
        Assert.Contains("KeyValueStores", writes);
        // Storage configurations are not copied raw (the seed's secret ids belong to the root tenant): the copier
        // reads the seed on main and writes to the stored placement.
        Assert.DoesNotContain("StorageConfigurations", writes);
        storageSeedCopier.Verify(c => c.CopyAsync(source.Object, target.Object, It.IsAny<string?>(), "new-stg"), Times.Once);
        // Mail configurations likewise: their secrets are stored again for the project.
        Assert.DoesNotContain("MailServerConfigurations", writes);
        mailSeedCopier.Verify(c => c.CopyAsync(source.Object, target.Object, It.IsAny<string?>(), "new-stg", "creator"), Times.Once);
        Assert.Contains("create:Roles", writes);
        Assert.Contains("index:Roles", writes);
        registry.Verify(c => c.InsertOneAsync(tenant, null, default), Times.Once);
        provider.Verify(p => p.GetDatabase(It.IsAny<string>()), Times.Never);
        root.Verify(d => d.GetCollection<BsonDocument>(It.IsAny<string>(), null), Times.Never);
        provider.Verify(p => p.GetDatabase("mongodb://main", "environment-db", false), Times.Never);
    }

    [Fact]
    public async Task MigrationRepository_ReusedInstance_ResolvesEachOperationsOwner()
    {
        var provider = new Mock<IDbContextProvider>(MockBehavior.Strict);
        var first = new Mock<IMongoCollection<MigrationTracker>>();
        var second = new Mock<IMongoCollection<MigrationTracker>>();
        provider.Setup(p => p.GetCollection<MigrationTracker>(IdentifierConstants.MigrationTrackerCollectionName))
            .Returns(() => BlocksContext.GetContext().TenantId == "dev" ? first.Object : second.Object);
        var repository = new MigrationRepository(provider.Object, new BlocksSecret(), new Blocks.TestSupport.PassThroughBlocksDataAccess());
        provider.VerifyNoOtherCalls(); // Construction must not capture a tenant collection.
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Write(string tenant)
        {
            using var context = new BlocksTestContext(tenantId: tenant);
            await gate.Task;
            await repository.CreateMigrationTrackerAsync(new MigrationTracker
            {
                ItemId = tenant, ProjectKey = "source", TargetedProjectKey = "target", TenantGroupId = "group"
            });
        }
        var pending = new[] { Write("dev"), Write("stg") };
        gate.SetResult(true);
        await Task.WhenAll(pending);

        first.Verify(c => c.InsertOneAsync(It.Is<MigrationTracker>(t => t.ItemId == "dev"), null, default), Times.Once);
        second.Verify(c => c.InsertOneAsync(It.Is<MigrationTracker>(t => t.ItemId == "stg"), null, default), Times.Once);
        first.Verify(c => c.InsertOneAsync(It.Is<MigrationTracker>(t => t.ItemId == "stg"), null, default), Times.Never);
        second.Verify(c => c.InsertOneAsync(It.Is<MigrationTracker>(t => t.ItemId == "dev"), null, default), Times.Never);
    }

    [Fact]
    public async Task ManagedServiceRepository_ReusedInstance_WritesRootAlwaysAndCopiesToEachOwnersTenantDb()
    {
        var provider = new Mock<IDbContextProvider>(MockBehavior.Strict);
        var secret = new BlocksSecret { DatabaseConnectionString = "mongodb://main", RootDatabaseName = "custom-root" };
        var destinations = new Dictionary<string, Mock<IMongoCollection<BlocksManagedService>>>();
        foreach (var owner in new[] { "dev", "stg", "root" })
        {
            var collection = new Mock<IMongoCollection<BlocksManagedService>>();
            var database = new Mock<IMongoDatabase>();
            database.Setup(d => d.GetCollection<BlocksManagedService>("BlocksManagedServices", null)).Returns(collection.Object);
            database.Setup(d => d.ListCollectionNamesAsync(It.IsAny<ListCollectionNamesOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Cursor(new[] { "BlocksManagedServices" }));
            destinations.Add(owner, collection);
            if (owner == "root") provider.Setup(p => p.GetDatabase("mongodb://main", "custom-root", false)).Returns(database.Object);
            else provider.Setup(p => p.GetDatabase(owner)).Returns(database.Object);
        }
        var repository = new ServiceManagementRepository(
            provider.Object, secret, new Mock<ITenants>().Object, NullLogger<ServiceManagementRepository>.Instance);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // "console" = tenant dev, impersonated: root only, no tenant copy.
        async Task Write(string owner)
        {
            using var context = new BlocksTestContext(tenantId: owner == "root" ? "dev" : owner, impersonated: owner == "root");
            await gate.Task;
            await repository.SaveAsync(new BlocksManagedService { ItemId = owner });
        }
        var tasks = destinations.Keys.Select(Write).ToArray();
        gate.SetResult(true);
        await Task.WhenAll(tasks);

        // Root receives every write exactly once.
        foreach (var owner in destinations.Keys)
        {
            destinations["root"].Verify(c => c.InsertOneAsync(It.Is<BlocksManagedService>(s => s.ItemId == owner), null, default), Times.Once);
        }
        // Each tenant DB only gets its own non-impersonated copy, never another owner's.
        foreach (var owner in new[] { "dev", "stg" })
        {
            destinations[owner].Verify(c => c.InsertOneAsync(It.Is<BlocksManagedService>(s => s.ItemId == owner), null, default), Times.Once);
            destinations[owner].Verify(c => c.InsertOneAsync(It.Is<BlocksManagedService>(s => s.ItemId != owner), null, default), Times.Never);
        }
    }

    private static IMongoIndexManager<BsonDocument> IndexManager(params BsonDocument[] indexes)
    {
        var manager = new Mock<IMongoIndexManager<BsonDocument>>();
        manager.Setup(m => m.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => Cursor(indexes));
        return manager.Object;
    }

    private static IAsyncCursor<T> Cursor<T>(IEnumerable<T> items)
    {
        var cursor = new Mock<IAsyncCursor<T>>();
        cursor.SetupGet(c => c.Current).Returns(items);
        cursor.SetupSequence(c => c.MoveNext(default)).Returns(true).Returns(false);
        cursor.SetupSequence(c => c.MoveNextAsync(default)).ReturnsAsync(true).ReturnsAsync(false);
        return cursor.Object;
    }
}
