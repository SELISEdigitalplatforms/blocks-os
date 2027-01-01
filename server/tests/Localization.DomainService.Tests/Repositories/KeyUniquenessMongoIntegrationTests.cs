using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using StorageDriver;
using Xunit;
using Localization.DomainService.Tests.Shared;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>
    /// SPEC3 against real MongoDB (EphemeralMongo through Blocks.TestSupport, or BLOCKS_TEST_MONGO_URI): the first save
    /// creates the unique indexes, concurrent creates leave one row, and renames by ItemId keep the key.
    /// Keys use the real KeyValidator (its read check races, as in production); the module validator is stubbed to
    /// "valid", so only the unique index stands between concurrent module writers.
    /// </summary>
    public sealed class KeyUniquenessMongoIntegrationTests : IDisposable
    {
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec3_" + Guid.NewGuid().ToString("N");
        private readonly string _tenantId = "spec3-tenant-" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly IMongoCollection<BlocksLanguageKey> _keys;
        private readonly IMongoCollection<BlocksLanguageModule> _modules;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly LocalizationUniquenessRepository _uniqueness;

        public KeyUniquenessMongoIntegrationTests()
        {
            TestBlocksContext.Set(_tenantId);
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            _keys = _database.GetCollection<BlocksLanguageKey>(LocalizationUniquenessRepository.KeyCollectionName);
            _modules = _database.GetCollection<BlocksLanguageModule>(LocalizationUniquenessRepository.ModuleCollectionName);
            _provider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database);
            _uniqueness = new LocalizationUniquenessRepository(_provider.Object, NullLogger<LocalizationUniquenessRepository>.Instance);
            // New keys are saved only into an existing module (SPEC42 finding 2).
            _modules.InsertOne(new BlocksLanguageModule { ItemId = "m1", ModuleName = "m1", Name = "m1" });
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private static Mock<IValidator<T>> Valid<T>()
        {
            var validator = new Mock<IValidator<T>>();
            validator.Setup(v => v.ValidateAsync(It.IsAny<T>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ValidationResult());
            return validator;
        }

        /// <param name="realValidator">False stubs the validator to "valid", so only the service and the index decide.</param>
        private KeyManagementService KeyService(bool realValidator = true)
        {
            var provider = new Mock<IServiceProvider>();
            provider.Setup(p => p.GetService(typeof(ILocalizationUniquenessRepository))).Returns(_uniqueness);
            var storageDriver = new Mock<IStorageDriverService>();
            var keyRepository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);
            return new KeyManagementService(keyRepository,
                new Mock<IKeyTimelineRepository>().Object, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                realValidator ? new KeyValidator(keyRepository) : Valid<KeyModel>().Object, NullLogger<KeyManagementService>.Instance, new Mock<ILanguageManagementService>().Object,
                ModuleService(), new Mock<IMessageClient>().Object, new Mock<IAssistantService>().Object,
                storageDriver.Object, new StorageHelper(NullLogger<StorageHelper>.Instance, storageDriver.Object), provider.Object,
                new Mock<INotificationService>().Object, new Mock<IGlossaryRepository>().Object);
        }

        private ModuleManagementService ModuleService() => new(
            Valid<Module>().Object, new ModuleRepository(_provider.Object), NullLogger<ModuleManagementService>.Instance,
            new Mock<IGlossaryRepository>().Object, new Mock<IKeyRepository>().Object, new Mock<IKeyTimelineRepository>().Object,
            glossaryChangeNotifier: null, uniquenessRepository: _uniqueness);

        private static KeyModel NewKey(string name, string module) => new()
        {
            ItemId = "",
            KeyName = name,
            ModuleId = module,
            IsNewKey = true,
            Resources = new[] { new Resource { Culture = "en-US", Value = name } },
            Routes = new List<string>(),
        };

        private static BlocksLanguageKey StoredKey(string id, string name, string module) => new()
        {
            ItemId = id,
            KeyName = name,
            ModuleId = module,
            TenantId = "t",
            CreateDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Resources = new[] { new Resource { Culture = "de-DE", Value = "OK" } },
            Routes = new List<string>(),
        };

        private async Task<HashSet<string>> IndexNamesAsync<T>(IMongoCollection<T> collection)
        {
            using var cursor = await collection.Indexes.ListAsync();
            return (await cursor.ToListAsync()).Select(i => i["name"].AsString).ToHashSet();
        }

        [Fact]
        public async Task The_first_module_save_creates_both_unique_indexes() // H1, example 4
        {
            (await ModuleService().SaveModuleAsync(new SaveModuleRequest { ModuleName = "app" })).Success.Should().BeTrue();

            var summary = await _uniqueness.GetDuplicateSummaryAsync(_tenantId);
            summary.KeyUniquenessEnforced.Should().BeTrue();
            summary.ModuleUniquenessEnforced.Should().BeTrue();
        }

        [Theory]
        [InlineData(20, true)]
        [InlineData(50, true)]
        [InlineData(20, false)]
        [InlineData(50, false)]
        public async Task Concurrent_saves_of_one_new_key_store_one_row(int writers, bool realValidator) // C1, C3, C11
        {
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = Enumerable.Range(0, writers).Select(_ => Task.Run(async () =>
            {
                await start.Task;
                return await KeyService(realValidator).SaveKeyAsync(NewKey("race.x", "m1"));
            })).ToList();
            start.SetResult();
            var results = await Task.WhenAll(calls);

            (await _keys.CountDocumentsAsync(k => k.KeyName == "race.x" && k.ModuleId == "m1")).Should().Be(1);
            results.Count(r => r.Success).Should().Be(1);
            results.Where(r => !r.Success).Should().OnlyContain(r =>
                r.ValidationErrors!.Single().PropertyName == "IsNewKey"
                && r.ValidationErrors!.Single().ErrorMessage == KeyManagementService.DuplicateKeyMessage
                && !(r.ErrorMessage ?? "").Contains("E11000"));
        }

        [Fact]
        public async Task New_key_saves_never_overwrite_a_stored_key() // C1: refused, not "updated"
        {
            await _keys.InsertOneAsync(StoredKey("k1", "race.y", "m1"));

            // The validator is bypassed, as for a writer that passed it just before the row appeared.
            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() =>
            {
                var key = NewKey("race.y", "m1");
                key.Resources = new[] { new Resource { Culture = "en-US", Value = $"writer {i}" } };
                return KeyService(realValidator: false).SaveKeyAsync(key);
            })));

            results.Should().OnlyContain(r => !r.Success && r.ValidationErrors!.Single().ErrorMessage == KeyManagementService.DuplicateKeyMessage);
            var row = await _keys.Find(k => k.KeyName == "race.y").SingleAsync();
            row.ItemId.Should().Be("k1");
            row.Resources.Single().Value.Should().Be("OK", "no new-key save may change the stored key");
        }

        [Fact]
        public async Task Insert_only_writes_of_one_new_pair_admit_exactly_one() // C1, repository level
        {
            (await _uniqueness.EnsureUniqueIndexesAsync(_tenantId)).KeyUniquenessEnforced.Should().BeTrue();
            var repository = new KeyRepository(_provider.Object);

            var outcomes = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(async () =>
            {
                try
                {
                    await repository.ReplaceKeyByIdAsync(StoredKey(Guid.NewGuid().ToString(), "race.z", "m1"), upsert: true);
                    return "inserted";
                }
                catch (MongoWriteException ex) when (DuplicateKeyRetry.IsDuplicateKey(ex))
                {
                    return "duplicate";
                }
            })));

            outcomes.Count(o => o == "inserted").Should().Be(1);
            outcomes.Count(o => o == "duplicate").Should().Be(19);
            (await _keys.CountDocumentsAsync(k => k.KeyName == "race.z")).Should().Be(1);
        }

        [Fact]
        public async Task Concurrent_bulk_saves_of_one_new_key_store_one_row() // C1 (bulk)
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
                KeyService().SaveKeysAsync(new List<KeyModel> { NewKey("race.bulk", "m1") }))));

            (await _keys.CountDocumentsAsync(k => k.KeyName == "race.bulk")).Should().Be(1);
            results.Count(r => r.Success).Should().Be(1);
            results.Where(r => !r.Success).Should().OnlyContain(r =>
                r.ErrorMessage!.Contains($"IsNewKey: {KeyManagementService.DuplicateKeyMessage}") && !r.ErrorMessage.Contains("E11000"));
        }

        [Fact]
        public async Task Concurrent_saves_of_one_new_module_store_one_module() // C2
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
                ModuleService().SaveModuleAsync(new SaveModuleRequest { ModuleName = "race-module" }))));

            (await _modules.CountDocumentsAsync(m => m.ModuleName == "race-module")).Should().Be(1);
            results.Where(r => !r.Success).Should().OnlyContain(r =>
                r.ValidationErrors!.Single().PropertyName == "ModuleName" && r.ValidationErrors!.Single().ErrorMessage == "Module name must be unique.");
        }

        [Fact]
        public async Task A_tenant_with_legacy_duplicate_keys_keeps_saving_without_the_key_index() // C6
        {
            await _keys.InsertManyAsync(new[] { StoredKey("d1", "dup", "m1"), StoredKey("d2", "dup", "m1") });

            (await KeyService().SaveKeyAsync(NewKey("fresh", "m1"))).Success.Should().BeTrue();

            (await IndexNamesAsync(_keys)).Should().NotContain(LocalizationUniquenessRepository.KeyIndexName);
            (await IndexNamesAsync(_modules)).Should().Contain(LocalizationUniquenessRepository.ModuleIndexName);
            (await _keys.CountDocumentsAsync(k => k.KeyName == "dup")).Should().Be(2, "duplicates are never merged or deleted");
        }

        [Fact]
        public async Task A_rename_by_ItemId_keeps_the_key_and_leaves_no_copy() // H3
        {
            await _keys.InsertOneAsync(StoredKey("k1", "btn.ok", "m1"));

            var result = await KeyService().SaveKeyAsync(new KeyModel
            {
                ItemId = "k1", KeyName = "btn.confirm", ModuleId = "m1", IsNewKey = false,
                Resources = new[] { new Resource { Culture = "de-DE", Value = "Bestätigen" } }, Routes = new List<string>(),
            });

            result.Success.Should().BeTrue();
            var rows = await _keys.Find(k => k.ModuleId == "m1").ToListAsync();
            var key = rows.Should().ContainSingle().Subject;
            key.ItemId.Should().Be("k1");
            key.KeyName.Should().Be("btn.confirm");
            key.CreateDate.Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        [Fact]
        public async Task A_move_by_ItemId_leaves_no_copy_in_the_previous_module() // H4
        {
            await _keys.InsertOneAsync(StoredKey("k1", "btn.ok", "m1"));
            await _modules.InsertOneAsync(new BlocksLanguageModule { ItemId = "m2", ModuleName = "m2", Name = "m2" });

            var result = await KeyService().SaveKeyAsync(new KeyModel
            {
                ItemId = "k1", KeyName = "btn.ok", ModuleId = "m2", Resources = new[] { new Resource { Culture = "de-DE", Value = "OK" } },
                Routes = new List<string>(),
            });

            result.Success.Should().BeTrue();
            (await _keys.CountDocumentsAsync(k => k.ModuleId == "m1")).Should().Be(0);
            (await _keys.Find(k => k.ItemId == "k1").SingleAsync()).ModuleId.Should().Be("m2");
        }

        [Fact]
        public async Task A_rename_onto_a_held_pair_is_refused_by_the_index_when_the_read_check_misses_it() // C4 (index)
        {
            await _keys.InsertManyAsync(new[] { StoredKey("k1", "a", "m1"), StoredKey("k2", "b", "m1") });
            (await _uniqueness.EnsureUniqueIndexesAsync(_tenantId)).KeyUniquenessEnforced.Should().BeTrue();

            // Straight to the repository, as a writer racing past the service's read check would.
            var renamed = StoredKey("k1", "b", "m1");
            var act = () => new KeyRepository(_provider.Object).ReplaceKeyByIdAsync(renamed, upsert: true);

            (await act.Should().ThrowAsync<MongoWriteException>()).Which.Should().Match<MongoWriteException>(ex => DuplicateKeyRetry.IsDuplicateKey(ex));
            (await _keys.Find(k => k.ItemId == "k1").SingleAsync()).KeyName.Should().Be("a");
        }

        [Fact]
        public async Task A_bulk_replace_with_MatchById_renames_in_place() // H7
        {
            await _keys.InsertOneAsync(StoredKey("k1", "a", "m1"));
            var renamed = StoredKey("k1", "a2", "m1");

            var errors = await new KeyRepository(_provider.Object).BulkSaveKeysAsync(new[] { new KeyBulkSave(renamed, false, false, MatchById: true) });

            errors.Should().BeEmpty();
            var key = (await _keys.Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync()).Should().ContainSingle().Subject;
            key.ItemId.Should().Be("k1");
            key.KeyName.Should().Be("a2");
        }

        private static KeyModel Existing(string id, string name, string module) => new()
        {
            ItemId = id, KeyName = name, ModuleId = module, IsNewKey = false,
            Resources = new[] { new Resource { Culture = "de-DE", Value = "Neu" } }, Routes = new List<string>(),
        };

        [Fact]
        public async Task A_move_into_a_module_that_does_not_exist_is_refused_and_writes_nothing() // review finding 3
        {
            await _keys.InsertOneAsync(StoredKey("k1", "btn.ok", "m1"));
            await _modules.InsertOneAsync(new BlocksLanguageModule { ItemId = "m2", ModuleName = "m2", Name = "m2" });

            var single = await KeyService().SaveKeyAsync(Existing("k1", "btn.ok", "missing"));
            var bulk = await KeyService().SaveKeysAsync(new List<KeyModel> { Existing("k1", "btn.ok", "missing") });

            single.Success.Should().BeFalse();
            single.ValidationErrors.Should().ContainSingle(f => f.PropertyName == "ModuleId" && f.ErrorMessage == "Module does not exist.");
            bulk.ErrorMessage.Should().Contain("Key 'btn.ok' in Module 'missing': ModuleId: Module does not exist.");
            var row = await _keys.Find(k => k.ItemId == "k1").SingleAsync();
            row.ModuleId.Should().Be("m1");
            row.Resources.Single().Value.Should().Be("OK");

            (await KeyService().SaveKeysAsync(new List<KeyModel> { Existing("k1", "btn.ok", "m2") })).Success.Should().BeTrue();
            (await _keys.Find(k => k.ItemId == "k1").SingleAsync()).ModuleId.Should().Be("m2");
        }

        [Fact]
        public async Task A_tag_only_write_after_a_concurrent_rename_keeps_the_rename() // review finding 2 (single)
        {
            (await _uniqueness.EnsureUniqueIndexesAsync(_tenantId)).KeyUniquenessEnforced.Should().BeTrue();
            await _keys.InsertOneAsync(StoredKey("k1", "a", "m1"));
            var stale = StoredKey("k1", "a", "m1");
            stale.GlossaryIds = new List<string> { "g1" };
            await _keys.UpdateOneAsync(k => k.ItemId == "k1", Builders<BlocksLanguageKey>.Update.Set(k => k.KeyName, "b"));

            (await new KeyRepository(_provider.Object).SetGlossaryIdsAsync(stale, false)).Should().BeTrue();

            var row = (await _keys.Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync()).Should().ContainSingle().Subject;
            row.KeyName.Should().Be("b");
            row.GlossaryIds.Should().Equal("g1");
        }

        [Fact]
        public async Task A_bulk_tag_only_write_after_a_concurrent_rename_keeps_the_rename() // review finding 2 (bulk)
        {
            (await _uniqueness.EnsureUniqueIndexesAsync(_tenantId)).KeyUniquenessEnforced.Should().BeTrue();
            await _keys.InsertOneAsync(StoredKey("k1", "a", "m1"));
            var stale = StoredKey("k1", "a", "m1");
            stale.GlossaryIds = new List<string> { "g1" };
            await _keys.UpdateOneAsync(k => k.ItemId == "k1", Builders<BlocksLanguageKey>.Update.Set(k => k.KeyName, "b"));

            var errors = await new KeyRepository(_provider.Object).BulkSaveKeysAsync(new[] { new KeyBulkSave(stale, GlossaryIdsOnly: true, SetGlossaryViolations: false) });

            errors.Should().BeEmpty();
            var row = (await _keys.Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync()).Should().ContainSingle().Subject;
            row.KeyName.Should().Be("b", "the stale copy must not be written back");
            row.GlossaryIds.Should().Equal("g1");
        }

        [Fact]
        public async Task A_tag_only_write_updates_the_resolved_legacy_duplicate() // review finding 2
        {
            await _keys.InsertManyAsync(new[] { StoredKey("d1", "dup", "m1"), StoredKey("d2", "dup", "m1") });
            var second = StoredKey("d2", "dup", "m1");
            second.GlossaryIds = new List<string> { "g1" };
            var repository = new KeyRepository(_provider.Object);

            (await repository.SetGlossaryIdsAsync(second, false)).Should().BeTrue();
            (await repository.BulkSaveKeysAsync(new[] { new KeyBulkSave(second, true, false) })).Should().BeEmpty();

            (await _keys.Find(k => k.ItemId == "d2").SingleAsync()).GlossaryIds.Should().Equal("g1");
            (await _keys.Find(k => k.ItemId == "d1").SingleAsync()).GlossaryIds.Should().BeNullOrEmpty();
            (await _keys.CountDocumentsAsync(k => k.KeyName == "dup")).Should().Be(2);
        }

        [Fact]
        public async Task A_bulk_tag_only_write_of_a_deleted_key_restores_it_by_id() // review finding 2 (missing key)
        {
            var gone = StoredKey("k1", "a", "m1");
            gone.GlossaryIds = new List<string> { "g1" };

            var errors = await new KeyRepository(_provider.Object).BulkSaveKeysAsync(new[] { new KeyBulkSave(gone, true, false) });

            errors.Should().BeEmpty();
            var row = (await _keys.Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync()).Should().ContainSingle().Subject;
            row.ItemId.Should().Be("k1");
            row.GlossaryIds.Should().Equal("g1");
        }
    }
}
