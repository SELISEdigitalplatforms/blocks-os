using Blocks.Genesis;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Events;
using Localization.Worker.Consumers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Moq;

namespace Workers.Tests.LocalizationHost
{
    /// <summary>
    /// The environment data migration end to end against real MongoDB: the real consumer, repository and
    /// uniqueness repository, with a source and a target tenant in separate databases. Only the timeline and
    /// notification calls (key management service) and the message client are mocked.
    /// </summary>
    public sealed class EnvironmentDataMigrationMongoTests : IDisposable
    {
        private const string Keys = "BlocksLanguageKeys";
        private const string Modules = "BlocksLanguageModules";

        private readonly MongoClient _client;
        private readonly string _runTag = Guid.NewGuid().ToString("N")[..10];
        private readonly List<string> _databases = new();
        private readonly Dictionary<string, IMongoDatabase> _tenants = new();
        private readonly List<(string Database, string Name, BsonDocument Command)> _commands = new();
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly Mock<IKeyManagementService> _keyManagementService = new();
        private readonly List<(IReadOnlyList<BlocksLanguageKey> Keys, string OperationId)> _timelines = new();
        private readonly RecordingLogger<EuroLMEnvironmentDataMigrationEventConsumer> _logger = new();
        private readonly string _owner;

        public EnvironmentDataMigrationMongoTests()
        {
            var settings = MongoClientSettings.FromConnectionString(MongoIntegrationFixture.ConnectionString);
            settings.ServerSelectionTimeout = TimeSpan.FromSeconds(30);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandStartedEvent>(e =>
            {
                lock (_commands)
                {
                    _commands.Add((e.DatabaseNamespace.DatabaseName, e.CommandName, e.Command.DeepClone().AsBsonDocument));
                }
            });
            _client = new MongoClient(settings);

            _provider.Setup(x => x.GetDatabase(It.IsAny<string>()))
                .Returns((string tenant) => _tenants.TryGetValue(tenant, out var db)
                    ? db
                    : throw new InvalidOperationException($"Unexpected tenant {tenant}"));

            _owner = NewTenant("owner");

            _keyManagementService.Setup(x => x.CreateBulkKeyTimelineEntriesAsync(
                    It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback<IReadOnlyList<BlocksLanguageKey>, IReadOnlyList<BlocksLanguageKey>, string, string, string>((k, _, _, _, op) => _timelines.Add((k, op)))
                .Returns(Task.CompletedTask);
            _keyManagementService.Setup(x => x.CreateBulkKeyTimelineEntriesAsync(
                    It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback<IReadOnlyList<BlocksLanguageKey>, string, string, string>((k, _, _, op) => _timelines.Add((k, op)))
                .Returns(Task.CompletedTask);
        }

        public void Dispose()
        {
            BlocksContext.ClearContext();
            foreach (var name in _databases)
            {
                _client.DropDatabase(name);
            }
            _client.Dispose();
        }

        // ---- Harness ----

        /// <summary>A tenant backed by its own throwaway database.</summary>
        private string NewTenant(string role)
        {
            var tenant = $"{role}_{Guid.NewGuid():N}"[..20];
            var name = $"edm_it_{_runTag}_{_databases.Count}";
            _databases.Add(name);
            _tenants[tenant] = _client.GetDatabase(name);
            return tenant;
        }

        private (string Source, string Target) NewPair() => (NewTenant("src"), NewTenant("tgt"));

        private IMongoCollection<T> Collection<T>(string tenant, string name) => _tenants[tenant].GetCollection<T>(name);

        private EuroLMEnvironmentDataMigrationEventConsumer Consumer(IEnvironmentDataMigrationRepository? repository = null) =>
            new(_keyManagementService.Object,
                repository ?? new EnvironmentDataMigrationRepository(_provider.Object),
                _logger,
                Mock.Of<IMessageClient>(),
                new LocalizationUniquenessRepository(_provider.Object, NullLogger<LocalizationUniquenessRepository>.Instance));

        private async Task MigrateAsync((string Source, string Target) pair, bool overwrite = true,
            IEnvironmentDataMigrationRepository? repository = null, string trackerId = "t1")
        {
            TestBlocksContext.Set(_owner);
            await Consumer(repository).Consume(new EnvironmentDataMigrationEvent
            {
                ProjectKey = pair.Source,
                TargetedProjectKey = pair.Target,
                ShouldOverWriteExistingData = overwrite,
                TrackerId = trackerId
            });
        }

        private async Task<BsonDocument> TrackerAsync(string trackerId = "t1") =>
            (await Collection<BsonDocument>(_owner, "MigrationTrackers").Find(new BsonDocument("_id", trackerId)).SingleAsync())["LanguageService"].AsBsonDocument;

        private static readonly DateTime Jan2026 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static BlocksLanguageModule Module(string id, string name, DateTime? updated = null, DateTime? created = null, string? displayName = null) =>
            new()
            {
                ItemId = id, ModuleName = name, Name = displayName ?? name,
                CreateDate = created ?? Jan2026, LastUpdateDate = updated ?? Jan2026,
                CreatedBy = "seed", LastUpdatedBy = "seed", TenantId = "seed"
            };

        private static BlocksLanguageKey Key(string id, string moduleId, string name, DateTime? created = null, params (string Culture, string Value)[] resources) =>
            new()
            {
                ItemId = id, ModuleId = moduleId, KeyName = name, Value = name,
                Resources = resources.Select(r => new Resource { Culture = r.Culture, Value = r.Value }).ToArray(),
                Routes = new List<string>(), CreateDate = created ?? Jan2026, LastUpdateDate = Jan2026,
                CreatedBy = "seed", LastUpdatedBy = "seed", TenantId = "seed"
            };

        private Task SeedAsync<T>(string tenant, string collection, IEnumerable<T> documents) =>
            documents.Any() ? Collection<T>(tenant, collection).InsertManyAsync(documents) : Task.CompletedTask;

        private async Task<List<BlocksLanguageKey>> KeysAsync(string tenant) =>
            await Collection<BlocksLanguageKey>(tenant, Keys).Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync();

        private async Task<List<BlocksLanguageModule>> ModulesAsync(string tenant) =>
            await Collection<BlocksLanguageModule>(tenant, Modules).Find(FilterDefinition<BlocksLanguageModule>.Empty).ToListAsync();

        /// <summary>
        /// The target's keys as (module name, key name, resources), sorted. Ids of new rows are generated per run,
        /// so runs on different database pairs are compared by module name instead of module id.
        /// </summary>
        private async Task<List<string>> DumpAsync(string tenant)
        {
            var moduleNames = (await ModulesAsync(tenant)).ToDictionary(m => m.ItemId, m => m.ModuleName);
            return (await KeysAsync(tenant))
                .Select(k => $"{moduleNames[k.ModuleId]}|{k.KeyName}|{string.Join(",", (k.Resources ?? Array.Empty<Resource>()).Select(r => $"{r.Culture}={r.Value}"))}")
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();
        }

        private List<BsonDocument> Commands(string tenant, string commandName, string collection)
        {
            var database = _tenants[tenant].DatabaseNamespace.DatabaseName;
            lock (_commands)
            {
                return _commands
                    .Where(c => c.Database == database && c.Name == commandName && c.Command[commandName] == collection)
                    .Select(c => c.Command)
                    .ToList();
            }
        }

        // ---- A1: duplicate source module names ----

        [Fact]
        public async Task A1_Duplicate_source_module_names_become_one_target_module_holding_all_keys()
        {
            var pair = NewPair();
            await SeedAsync(pair.Source, Modules, new[]
            {
                Module("m1", "common", updated: Jan2026, displayName: "Old"),
                Module("m2", "common", updated: Jan2026.AddMonths(1), displayName: "New")
            });
            await SeedAsync(pair.Source, Keys, new[] { Key("k-save", "m1", "save"), Key("k-cancel", "m2", "cancel") });

            await MigrateAsync(pair);

            var module = (await ModulesAsync(pair.Target)).Should().ContainSingle().Subject;
            module.ModuleName.Should().Be("common");
            module.Name.Should().Be("New");
            (await KeysAsync(pair.Target)).Select(k => (k.ModuleId, k.KeyName))
                .Should().BeEquivalentTo(new[] { (module.ItemId, "save"), (module.ItemId, "cancel") });
            (await TrackerAsync())["IsCompleted"].AsBoolean.Should().BeTrue();
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("Deduplicated 1 source modules"));
        }

        // ---- A2: legacy duplicate target module ----

        [Fact]
        public async Task A2_A_duplicate_target_module_updates_the_oldest_row_and_leaves_the_other_untouched()
        {
            var pair = NewPair();
            await SeedAsync(pair.Target, Modules, new[]
            {
                Module("t2", "common", created: new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc), displayName: "T2"),
                Module("t1", "common", created: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), displayName: "T1")
            });
            var t2Before = await Collection<BsonDocument>(pair.Target, Modules).Find(new BsonDocument("_id", "t2")).SingleAsync();
            await SeedAsync(pair.Source, Modules, new[] { Module("s1", "common", displayName: "From source") });
            await SeedAsync(pair.Source, Keys, new[] { Key("k-save", "s1", "save") });

            await MigrateAsync(pair);

            var modules = await ModulesAsync(pair.Target);
            modules.Should().HaveCount(2);
            modules.Single(m => m.ItemId == "t1").Name.Should().Be("From source");
            (await Collection<BsonDocument>(pair.Target, Modules).Find(new BsonDocument("_id", "t2")).SingleAsync()).Equals(t2Before).Should().BeTrue();
            (await KeysAsync(pair.Target)).Should().ContainSingle().Which.ModuleId.Should().Be("t1");
            (await TrackerAsync())["IsCompleted"].AsBoolean.Should().BeTrue();
            _logger.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("has 1 module names with duplicate rows")).Should().Be(1);
        }

        // ---- A3: legacy duplicate target key, deterministic ----

        [Fact]
        public async Task A3_A_duplicate_target_key_merges_into_the_oldest_row_whatever_the_insertion_order()
        {
            var results = new List<(string K1Resources, BsonDocument K2)>();
            for (var run = 0; run < 5; run++)
            {
                var pair = NewPair();
                await SeedAsync(pair.Target, Modules, new[] { Module("t1", "common") });
                var k1 = Key("k1", "t1", "save", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), ("de", "Speichern"));
                var k2 = Key("k2", "t1", "save", new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc));
                // Alternate which duplicate MongoDB stores (and so returns) first.
                await SeedAsync(pair.Target, Keys, run % 2 == 0 ? new[] { k1, k2 } : new[] { k2, k1 });
                var k2Before = await Collection<BsonDocument>(pair.Target, Keys).Find(new BsonDocument("_id", "k2")).SingleAsync();
                await SeedAsync(pair.Source, Modules, new[] { Module("s1", "common") });
                await SeedAsync(pair.Source, Keys, new[] { Key("sk", "s1", "save", null, ("fr", "Enregistrer")) });

                await MigrateAsync(pair);

                var keys = await KeysAsync(pair.Target);
                keys.Should().HaveCount(2);
                var k1After = keys.Single(k => k.ItemId == "k1");
                var k2After = await Collection<BsonDocument>(pair.Target, Keys).Find(new BsonDocument("_id", "k2")).SingleAsync();
                k2After.Equals(k2Before).Should().BeTrue();
                results.Add((string.Join(",", k1After.Resources.Select(r => $"{r.Culture}={r.Value}")), k2After));
                (await TrackerAsync())["IsCompleted"].AsBoolean.Should().BeTrue();
            }

            results.Select(r => r.K1Resources).Should().AllBe("de=Speichern,fr=Enregistrer");
        }

        // ---- A4: null source resources ----

        [Fact]
        public async Task A4_A_source_key_without_translations_keeps_the_targets_and_a_full_one_merges()
        {
            var pair = NewPair();
            await SeedAsync(pair.Target, Modules, new[] { Module("t1", "common") });
            var keep = Key("tk-save", "t1", "save", null, ("en", "Save"), ("de", "Speichern"));
            keep.IsPartiallyTranslated = false;
            await SeedAsync(pair.Target, Keys, new[] { keep, Key("tk-ok", "t1", "ok", null, ("en", "OK"), ("de", "Gut")) });
            await SeedAsync(pair.Source, Modules, new[] { Module("s1", "common") });
            var nullSource = Key("sk-save", "s1", "save");
            nullSource.Resources = null!;
            nullSource.IsPartiallyTranslated = true;
            nullSource.Value = "Save!";
            await SeedAsync(pair.Source, Keys, new[] { nullSource, Key("sk-ok", "s1", "ok", null, ("de", "Okay"), ("fr", "D'accord")) });

            await MigrateAsync(pair);

            var keys = (await KeysAsync(pair.Target)).ToDictionary(k => k.KeyName);
            keys["save"].Resources.Select(r => (r.Culture, r.Value)).Should().Equal(("en", "Save"), ("de", "Speichern"));
            keys["save"].IsPartiallyTranslated.Should().BeFalse();
            keys["save"].Value.Should().Be("Save!");
            keys["ok"].Resources.Select(r => (r.Culture, r.Value)).Should().Equal(("en", "OK"), ("de", "Okay"), ("fr", "D'accord"));
        }

        // ---- A5 / A6: batching ----

        private async Task<(string Source, string Target)> SeedBatchingAsync()
        {
            var pair = NewPair();
            await SeedAsync(pair.Source, Modules, new[] { Module("s1", "common") });
            await SeedAsync(pair.Target, Modules, new[] { Module("t1", "common") });
            await SeedAsync(pair.Source, Keys, Enumerable.Range(0, 2500)
                .Select(i => Key($"sk{i:D5}", "s1", $"key{i}", null, ("en", $"source {i}"))));
            await SeedAsync(pair.Target, Keys, Enumerable.Range(0, 1200)
                .Select(i => Key($"tk{i:D5}", "t1", $"key{i}", null, ("de", $"target {i}"))));
            return pair;
        }

        [Fact]
        public async Task A5_Overwrite_copies_2500_keys_in_three_bounded_batches_under_one_operation()
        {
            var pair = await SeedBatchingAsync();
            lock (_commands) _commands.Clear();

            await MigrateAsync(pair);

            var lookups = Commands(pair.Target, "find", Keys).Where(c => c["filter"].AsBsonDocument.Contains("$or")).ToList();
            lookups.Should().HaveCount(3);
            lookups.Select(c => c["filter"]["$or"].AsBsonArray.Count).Should().Equal(1000, 1000, 500);
            Commands(pair.Source, "find", Keys).Where(c => c["filter"].AsBsonDocument.Contains("_id"))
                .Select(c => c["filter"]["_id"]["$in"].AsBsonArray.Count).Should().Equal(1000, 1000, 500);
            Commands(pair.Target, "update", Keys).Should().HaveCount(3);
            Commands(pair.Target, "update", Keys).Select(c => c["updates"].AsBsonArray.Count).Should().Equal(1000, 1000, 500);

            _timelines.Select(t => t.Keys.Count).Should().Equal(1000, 1000, 500);
            _timelines.Select(t => t.OperationId).Distinct().Should().ContainSingle();
            var keys = await KeysAsync(pair.Target);
            keys.Should().HaveCount(2500);
            keys.Single(k => k.KeyName == "key0").Resources.Select(r => r.Culture).Should().Equal("de", "en");
            (await TrackerAsync())["IsCompleted"].AsBoolean.Should().BeTrue();
        }

        [Fact]
        public async Task A6_Without_overwrite_only_the_1300_missing_keys_are_inserted_under_one_operation()
        {
            var pair = await SeedBatchingAsync();
            var before = await Collection<BsonDocument>(pair.Target, Keys).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();

            await MigrateAsync(pair, overwrite: false);

            var after = await Collection<BsonDocument>(pair.Target, Keys).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
            after.Should().HaveCount(2500);
            var afterById = after.ToDictionary(d => d["_id"].AsString);
            before.Should().OnlyContain(d => afterById[d["_id"].AsString] == d);
            _timelines.Sum(t => t.Keys.Count).Should().Be(1300);
            _timelines.Select(t => t.OperationId).Distinct().Should().ContainSingle();
            _keyManagementService.Verify(x => x.CreateBulkKeyTimelineEntriesAsync(
                It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        // ---- A7: failure and rerun ----

        [Fact]
        public async Task A7_A_failed_batch_keeps_earlier_batches_and_a_rerun_matches_a_clean_run()
        {
            var failing = await SeedBatchingAsync();
            var faulty = new FaultyRepository(new EnvironmentDataMigrationRepository(_provider.Object), failOnKeyWrite: 2);

            var act = () => MigrateAsync(failing, repository: faulty);

            await act.Should().ThrowAsync<MongoException>().WithMessage("injected failure");
            // Batch 1 (key0..key999, all already in the target) is written; batch 2 onwards is not.
            var partial = (await KeysAsync(failing.Target)).ToDictionary(k => k.KeyName);
            partial.Should().HaveCount(1200);
            partial["key999"].Resources.Select(r => r.Culture).Should().Equal("de", "en");
            partial["key1000"].Resources.Select(r => r.Culture).Should().Equal("de");
            var tracker = await TrackerAsync();
            tracker["IsCompleted"].AsBoolean.Should().BeFalse();
            tracker["ErrorMessage"].AsString.Should().Be("injected failure");
            _timelines.Should().ContainSingle();

            await MigrateAsync(failing);
            (await TrackerAsync())["IsCompleted"].AsBoolean.Should().BeTrue();

            var clean = await SeedBatchingAsync();
            await MigrateAsync(clean, trackerId: "t2");

            (await DumpAsync(failing.Target)).Should().Equal(await DumpAsync(clean.Target));
            (await KeysAsync(failing.Target)).GroupBy(k => (k.ModuleId, k.KeyName)).Should().OnlyContain(g => g.Count() == 1);
        }

        // ---- A8: the run that used to fail on duplicate names ----

        [Fact]
        public async Task A8_Three_duplicate_source_module_names_complete_in_a_single_run()
        {
            var pair = NewPair();
            var modules = new List<BlocksLanguageModule>();
            var keys = new List<BlocksLanguageKey>();
            foreach (var name in new[] { "common", "auth", "orders" })
            {
                for (var copy = 0; copy < 2; copy++)
                {
                    var id = $"{name}-{copy}";
                    modules.Add(Module(id, name, updated: Jan2026.AddDays(copy)));
                    keys.Add(Key($"k-{id}", id, $"key-{copy}"));
                }
            }
            await SeedAsync(pair.Source, Modules, modules);
            await SeedAsync(pair.Source, Keys, keys);

            await MigrateAsync(pair);

            var targetModules = await ModulesAsync(pair.Target);
            targetModules.Select(m => m.ModuleName).Should().BeEquivalentTo("common", "auth", "orders");
            (await KeysAsync(pair.Target)).Should().HaveCount(6);
            (await TrackerAsync())["IsCompleted"].AsBoolean.Should().BeTrue();
            // A clean target gets its unique indexes, so the migration ran with them in place.
            var indexes = await (await Collection<BsonDocument>(pair.Target, Modules).Indexes.ListAsync()).ToListAsync();
            indexes.Select(i => i["name"].AsString).Should().Contain(LocalizationUniquenessRepository.ModuleIndexName);
        }

        /// <summary>The real repository, with one key bulk write failing.</summary>
        private sealed class FaultyRepository : IEnvironmentDataMigrationRepository
        {
            private readonly IEnvironmentDataMigrationRepository _inner;
            private readonly int _failOnKeyWrite;
            private int _keyWrites;

            public FaultyRepository(IEnvironmentDataMigrationRepository inner, int failOnKeyWrite)
            {
                _inner = inner;
                _failOnKeyWrite = failOnKeyWrite;
            }

            public Task<BulkUpsertResult> BulkUpsertKeysByModuleNameAndKeyNameAsync(List<BlocksLanguageKey> keys, List<BlocksLanguageKey> existingTargetKeys,
                Dictionary<string, string> targetModuleNameToIdMap, string tenantId, bool shouldOverwrite) =>
                ++_keyWrites == _failOnKeyWrite
                    ? throw new MongoException("injected failure")
                    : _inner.BulkUpsertKeysByModuleNameAndKeyNameAsync(keys, existingTargetKeys, targetModuleNameToIdMap, tenantId, shouldOverwrite);

            public Task<List<BlocksLanguageModule>> GetAllModulesAsync(string tenantId) => _inner.GetAllModulesAsync(tenantId);
            public Task<List<BlocksLanguageKey>> GetAllKeysAsync(string tenantId) => _inner.GetAllKeysAsync(tenantId);
            public Task<List<SourceKeyRef>> GetKeyRefsAsync(string tenantId) => _inner.GetKeyRefsAsync(tenantId);
            public Task<List<BlocksLanguageKey>> GetExistingKeysByItemIdsAsync(List<string> itemIds, string tenantId) => _inner.GetExistingKeysByItemIdsAsync(itemIds, tenantId);
            public Task<List<BlocksLanguageKey>> GetExistingKeysByModuleNameAndKeyNameAsync(List<(string ModuleName, string KeyName)> moduleKeyPairs,
                Dictionary<string, string> moduleNameToIdMap, string tenantId) => _inner.GetExistingKeysByModuleNameAndKeyNameAsync(moduleKeyPairs, moduleNameToIdMap, tenantId);
            public Task<List<BlocksLanguageModule>> GetExistingModulesByNamesAsync(List<string> moduleNames, string tenantId) => _inner.GetExistingModulesByNamesAsync(moduleNames, tenantId);
            public Task BulkUpsertModulesAsync(List<BlocksLanguageModule> modules, string tenantId, bool shouldOverwrite) => _inner.BulkUpsertModulesAsync(modules, tenantId, shouldOverwrite);
            public Task BulkUpsertModulesByNameAsync(List<BlocksLanguageModule> modules, IReadOnlyList<BlocksLanguageModule> existingTargetModules, string tenantId, bool shouldOverwrite) =>
                _inner.BulkUpsertModulesByNameAsync(modules, existingTargetModules, tenantId, shouldOverwrite);
            public Task<BulkUpsertResult> BulkUpsertKeysAsync(List<BlocksLanguageKey> keys, List<BlocksLanguageKey> existingTargetKeys, string tenantId, bool shouldOverwrite) =>
                _inner.BulkUpsertKeysAsync(keys, existingTargetKeys, tenantId, shouldOverwrite);
            public Task UpdateMigrationTrackerAsync(string trackerId, ServiceMigrationStatus LanguageServiceStatus) => _inner.UpdateMigrationTrackerAsync(trackerId, LanguageServiceStatus);
            public Task<long> CountUntrimmedKeyNamesAsync(IEnumerable<string> moduleIds, string tenantId) => _inner.CountUntrimmedKeyNamesAsync(moduleIds, tenantId);
        }
    }
}
