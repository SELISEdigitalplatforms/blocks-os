using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Blocks.TestSupport;
using Configuration.DomainService.Notification.Push;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.Services;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using FluentValidation;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Configuration.DomainService.Tests.Integration
{
    /// <summary>
    /// <see cref="ConsoleNotificationConfigReader"/> against a real mongod (#113): the root tenant's database and
    /// <c>BlocksRootDb</c> are separate throwaway databases keyed by (connection string, database name), as the reader asks
    /// for them. Also the os <c>Gets</c> legacy branch composed with the real repository.
    /// </summary>
    [Collection(MongoIntegrationCollection.Name)]
    public sealed class ConsoleNotificationConfigReaderTests : IDisposable
    {
        private const string MainCluster = "mongodb://main-cluster";
        private const string OtherCluster = "mongodb://other-cluster";
        private const string RootDbName = "BlocksRootDb";
        private const string RootTenantDbName = "root_tenant_db";
        private const string RootTenantId = "ROOT";
        private const string ProjectTenantId = "PROJECT";

        private readonly MongoIntegrationFixture _fixture;
        private readonly string _run = Guid.NewGuid().ToString("N")[..8];
        private readonly HashSet<string> _created = new();
        private readonly List<(string Connection, string Database)> _opened = new();

        public ConsoleNotificationConfigReaderTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        public void Dispose()
        {
            foreach (var name in _created)
            {
                _fixture.Client.DropDatabase(name);
            }
        }

        // (connection, db) -> one physical throwaway database.
        private IMongoDatabase Db(string connection, string dbName)
        {
            var cluster = connection == OtherCluster ? "o" : "m";
            var physical = $"cn_{_run}_{cluster}_{dbName}";
            if (physical.Length > 60) physical = physical[..60];
            _created.Add(physical);
            return _fixture.Client.GetDatabase(physical);
        }

        /// <summary>Resolves databases like the Genesis provider and counts every <c>GetDatabase</c> call (C13).</summary>
        private sealed class CountingProvider : IDbContextProvider
        {
            private readonly ConsoleNotificationConfigReaderTests _owner;
            private readonly Func<string, string, IMongoDatabase>? _override;

            public CountingProvider(ConsoleNotificationConfigReaderTests owner, Func<string, string, IMongoDatabase>? resolve = null)
            {
                _owner = owner;
                _override = resolve;
            }

            public IMongoDatabase GetDatabase(string tenantId)
            {
                _owner._opened.Add(("tenant:" + tenantId, tenantId));
                return _owner.Db(MainCluster, "bytenant_" + tenantId);
            }

            public IMongoDatabase? GetDatabase() => throw new NotSupportedException("the reader never reads the context database");

            public IMongoDatabase GetDatabase(string connectionString, string databaseName, bool isCacheRefreshed = false)
            {
                _owner._opened.Add((connectionString, databaseName));
                return (_override ?? _owner.Db)(connectionString, databaseName);
            }

            public IMongoCollection<T> GetCollection<T>(string collectionName) => throw new NotSupportedException();
            public IMongoCollection<T> GetCollection<T>(string tenantId, string collectionName) => throw new NotSupportedException();
        }

        private static IBlocksSecret Secret()
        {
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns(MainCluster);
            secret.SetupGet(s => s.RootDatabaseName).Returns(RootDbName);
            return secret.Object;
        }

        private ConsoleNotificationConfigReader Reader(Func<string, string, IMongoDatabase>? resolve = null) =>
            new(new CountingProvider(this, resolve), Secret());

        private static Tenant RootTenant(string connection = MainCluster, string dbName = RootTenantDbName) => new()
        {
            TenantId = RootTenantId,
            IsRootTenant = true,
            DBName = dbName,
            DbConnectionString = connection,
            JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = string.Empty }
        };

        private IMongoDatabase RootTenantDb => Db(MainCluster, RootTenantDbName);
        private IMongoDatabase BlocksRootDb => Db(MainCluster, RootDbName);

        private static NotificationConfiguration Config(string name, NotificationScope scope = NotificationScope.Console, bool builtIn = true, string? method = null, int day = 0) => new()
        {
            ItemId = "id-" + name + "-" + Guid.NewGuid().ToString("N")[..6],
            Name = name,
            NotifyMethod = method ?? name,
            Scope = scope,
            IsBuiltIn = builtIn,
            CreatedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(day)
        };

        private static async Task Store(IMongoDatabase db, params NotificationConfiguration[] configs)
        {
            var entries = configs.Select(c => new KeyValueEntry
            {
                ItemId = Guid.NewGuid().ToString("N"),
                Key = "notification-config:" + c.Name.Trim(),
                Value = c.ToBsonDocument()
            });
            await db.GetCollection<KeyValueEntry>("KeyValueStores").InsertManyAsync(entries);
        }

        private static Task StoreRaw(IMongoDatabase db, string key, BsonValue value) =>
            db.GetCollection<KeyValueEntry>("KeyValueStores").InsertOneAsync(new KeyValueEntry { ItemId = Guid.NewGuid().ToString("N"), Key = key, Value = value });

        private static async Task<List<BsonDocument>> Snapshot(IMongoDatabase db) =>
            await db.GetCollection<BsonDocument>("KeyValueStores").Find(FilterDefinition<BsonDocument>.Empty).Sort("{_id: 1}").ToListAsync();

        [Fact]
        public async Task Reads_every_config_row_of_both_databases_unfiltered_and_skips_other_keys_and_non_documents()
        {
            await Store(RootTenantDb,
                Config("schema-import"), Config("user-created", NotificationScope.App), Config("my-console", builtIn: false));
            await StoreRaw(RootTenantDb, "notification-config:broken", new BsonString("not a document"));
            await StoreRaw(RootTenantDb, "notification-config:null", BsonNull.Value);
            await StoreRaw(RootTenantDb, "other:schema-export", Config("schema-export").ToBsonDocument());
            await StoreRaw(RootTenantDb, "xnotification-config:anchored", Config("anchored").ToBsonDocument());
            await Store(BlocksRootDb, Config("workflow-import"));

            var rows = await Reader().GetAsync(RootTenant());

            rows.Select(r => r.Name).Should().BeEquivalentTo("schema-import", "user-created", "my-console", "workflow-import");
            rows.Single(r => r.Name == "user-created").Scope.Should().Be(NotificationScope.App);
        }

        [Fact]
        public async Task H7_root_tenant_rows_shadow_BlocksRootDb_rows_of_the_same_trimmed_name_whatever_their_kind()
        {
            var tenantRow = Config("shared", builtIn: false, method: "tenant-method");
            await Store(RootTenantDb, tenantRow, Config("only-tenant"));
            await Store(BlocksRootDb, Config(" shared ", method: "root-method"), Config("only-root"));

            var rows = await Reader().GetAsync(RootTenant());

            rows.Select(r => r.Name).Should().BeEquivalentTo("shared", "only-tenant", "only-root");
            var shared = rows.Single(r => r.Name == "shared");
            shared.NotifyMethod.Should().Be("tenant-method");
            shared.IsBuiltIn.Should().BeFalse();
        }

        [Fact]
        public async Task C13_two_reads_for_two_databases()
        {
            await Store(RootTenantDb, Config("a"));
            await Store(BlocksRootDb, Config("b"));

            await Reader().GetAsync(RootTenant());

            _opened.Should().Equal((MainCluster, RootTenantDbName), (MainCluster, RootDbName));
        }

        [Fact]
        public async Task C13_H8_one_read_when_the_root_tenant_database_is_BlocksRootDb()
        {
            await Store(BlocksRootDb, Config("a"), Config("b"));

            var rows = await Reader().GetAsync(RootTenant(MainCluster, RootDbName));

            _opened.Should().Equal((MainCluster, RootDbName));
            rows.Select(r => r.Name).Should().BeEquivalentTo("a", "b");
        }

        [Fact]
        public async Task The_same_database_name_on_another_cluster_is_a_different_database()
        {
            await Store(Db(OtherCluster, RootDbName), Config("on-other"));
            await Store(BlocksRootDb, Config("on-main"));

            var rows = await Reader().GetAsync(RootTenant(OtherCluster, RootDbName));

            _opened.Should().Equal((OtherCluster, RootDbName), (MainCluster, RootDbName));
            rows.Select(r => r.Name).Should().BeEquivalentTo("on-other", "on-main");
        }

        [Fact]
        public async Task A_root_tenant_without_database_settings_is_opened_by_its_tenant_id()
        {
            await Store(Db(MainCluster, "bytenant_" + RootTenantId), Config("by-id"));

            var rows = await Reader().GetAsync(RootTenant(connection: "", dbName: ""));

            _opened.First().Should().Be(("tenant:" + RootTenantId, RootTenantId));
            rows.Select(r => r.Name).Should().Contain("by-id");
        }

        [Fact]
        public async Task C4_a_failing_read_throws_to_the_caller()
        {
            await Store(RootTenantDb, Config("a"));
            var reader = Reader((connection, db) => db == RootDbName
                ? throw new TimeoutException("A timeout occurred after 30000ms selecting a server.")
                : Db(connection, db));

            var act = () => reader.GetAsync(RootTenant());

            await act.Should().ThrowAsync<TimeoutException>();
        }

        [Fact]
        public async Task C4_a_row_that_does_not_deserialize_throws_to_the_caller()
        {
            await StoreRaw(RootTenantDb, "notification-config:bad", new BsonDocument("CreatedDate", "not a date"));

            var act = () => Reader().GetAsync(RootTenant());

            await act.Should().ThrowAsync<Exception>();
        }

        [Fact]
        public async Task C8_reading_writes_nothing()
        {
            await Store(RootTenantDb, Config("a"), Config("b", NotificationScope.App));
            await Store(BlocksRootDb, Config("c"));
            var tenantBefore = await Snapshot(RootTenantDb);
            var rootBefore = await Snapshot(BlocksRootDb);

            await Reader().GetAsync(RootTenant());

            (await Snapshot(RootTenantDb)).Should().Equal(tenantBefore);
            (await Snapshot(BlocksRootDb)).Should().Equal(rootBefore);
            (await RootTenantDb.ListCollectionNames().ToListAsync()).Should().Equal("KeyValueStores");
        }

        // ---------- the service over the real reader and repository ----------

        /// <summary>The project's own database for the repository: the context database (legacy collection or KV).</summary>
        private sealed class ProjectProvider : IDbContextProvider
        {
            private readonly IMongoDatabase _db;
            public ProjectProvider(IMongoDatabase db) => _db = db;
            public IMongoDatabase GetDatabase(string tenantId) => _db;
            public IMongoDatabase? GetDatabase() => _db;
            public IMongoDatabase GetDatabase(string connectionString, string databaseName, bool isCacheRefreshed = false) => _db;
            public IMongoCollection<T> GetCollection<T>(string collectionName) => _db.GetCollection<T>(collectionName);
            public IMongoCollection<T> GetCollection<T>(string tenantId, string collectionName) => _db.GetCollection<T>(collectionName);
        }

        private ConfigurationService Service(IMongoDatabase projectDb)
        {
            var tenants = new Mock<ITenants>();
            tenants.Setup(t => t.GetTenantByID(RootTenantId)).Returns(RootTenant());
            return new ConfigurationService(
                new ConfigurationRepository(new ProjectProvider(projectDb), new InMemoryKeyValueStore(), new PassThroughBlocksDataAccess()),
                Mock.Of<IValidator<SaveNotificationConfigurationRequest>>(),
                Mock.Of<IMessageClient>(),
                tenants.Object,
                Mock.Of<INotificationAudienceGrantGuard>(),
                new NotificationPushOptionsService(new NotificationPushOptionsRepository(new InMemoryKeyValueStore()),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<NotificationPushOptionsService>.Instance),
                Reader(),
                new RecordingLogger<ConfigurationService>());
        }

        [Fact]
        public async Task H6_the_legacy_branch_returns_todays_legacy_page_followed_by_the_appended_set()
        {
            var projectDb = Db(MainCluster, "project_legacy");
            var legacy = projectDb.GetCollection<NotificationConfiguration>("NotificationConfigurations");
            await legacy.InsertManyAsync(new[]
            {
                Config("own-1", NotificationScope.App, day: 9),
                Config("own-2", NotificationScope.Both, day: 8),
                Config("own-3", NotificationScope.App, day: 7),
            });
            await Store(RootTenantDb,
                Config("schema-import", day: 3), Config("user-created", NotificationScope.App, day: 5), Config("my-console", builtIn: false, day: 6));
            await Store(BlocksRootDb, Config("workflow-import", day: 1));
            using var _ = new BlocksTestContext(tenantId: ProjectTenantId, impersonated: true, originalTenantId: RootTenantId);

            var withFlag = await Service(projectDb).GetNotificationConfigurationsAsync(
                new GetNotificationConfigurationsRequest { Page = 0, PageSize = 2, IncludeConsoleBuiltIns = true });
            var without = await Service(projectDb).GetNotificationConfigurationsAsync(
                new GetNotificationConfigurationsRequest { Page = 0, PageSize = 2 });

            without.Configurations.Select(c => c.Name).Should().Equal("own-1", "own-2");
            without.TotalCount.Should().Be(3);
            withFlag.Configurations.Select(c => c.Name).Should().Equal("own-1", "own-2", "schema-import", "workflow-import");
            withFlag.TotalCount.Should().Be(3);
            (await legacy.CountDocumentsAsync(FilterDefinition<NotificationConfiguration>.Empty)).Should().Be(3);
        }
    }
}
