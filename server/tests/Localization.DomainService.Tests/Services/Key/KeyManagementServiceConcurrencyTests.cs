using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Tests.Shared;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using StorageDriver;
using Xunit;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests.Services.Key
{
    /// <summary>
    /// SPEC42 D1 (finding 3) against real MongoDB: optional optimistic concurrency on Key/Save and Key/SaveKeys through
    /// <see cref="KeyModel.ExpectedLastUpdateDate"/>. H7–H9, C3–C5 and the bulk race detection.
    /// </summary>
    public sealed class KeyManagementServiceConcurrencyTests : IDisposable
    {
        private static readonly DateTime StoredDate = new(2027, 1, 5, 10, 0, 0, 123, DateTimeKind.Utc);

        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec42_" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly IMongoCollection<BlocksLanguageKey> _keys;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly Mock<IKeyTimelineRepository> _timeline = new();
        private readonly Mock<IMessageClient> _messages = new();
        private readonly Mock<IModuleManagementService> _modules = new();
        private readonly KeyRepository _repository;
        private readonly KeyManagementService _service;

        public KeyManagementServiceConcurrencyTests()
        {
            TestBlocksContext.Set("spec42-tenant");
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            _keys = _database.GetCollection<BlocksLanguageKey>(LocalizationUniquenessRepository.KeyCollectionName);
            _provider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database);
            ModuleMocks.AllExist(_modules, "m1");
            _repository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);

            var validator = new Mock<IValidator<KeyModel>>();
            validator.Setup(v => v.ValidateAsync(It.IsAny<KeyModel>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ValidationResult());
            var storageDriver = new Mock<IStorageDriverService>();
            _service = new KeyManagementService(_repository, _timeline.Object, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                validator.Object, NullLogger<KeyManagementService>.Instance, new Mock<ILanguageManagementService>().Object,
                _modules.Object, _messages.Object, new Mock<IAssistantService>().Object, storageDriver.Object,
                new StorageHelper(NullLogger<StorageHelper>.Instance, storageDriver.Object), new Mock<IServiceProvider>().Object,
                new Mock<INotificationService>().Object, new Mock<IGlossaryRepository>().Object);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private async Task StoreAsync(string id, string name, string text = "Stored", DateTime? lastUpdate = null) =>
            await _keys.InsertOneAsync(new BlocksLanguageKey
            {
                ItemId = id,
                KeyName = name,
                ModuleId = "m1",
                TenantId = "spec42-tenant",
                LastUpdateDate = lastUpdate ?? StoredDate,
                Resources = new[] { new Resource { Culture = "en-US", Value = text } },
                Routes = new List<string>(),
            });

        private static KeyModel Save(string id, string name, string text, DateTime? expected, bool publish = false) => new()
        {
            ItemId = id,
            KeyName = name,
            ModuleId = "m1",
            Resources = new[] { new Resource { Culture = "en-US", Value = text } },
            ExpectedLastUpdateDate = expected,
            ShouldPublish = publish,
        };

        private async Task<BlocksLanguageKey?> StoredAsync(string id) => await _keys.Find(k => k.ItemId == id).FirstOrDefaultAsync();

        // ---- single save ----

        [Fact]
        public async Task H7_a_save_with_the_stored_date_to_the_millisecond_is_written()
        {
            await StoreAsync("k1", "greeting");

            var result = await _service.SaveKeyAsync(Save("k1", "greeting", "Hello", StoredDate));

            result.Success.Should().BeTrue();
            result.KeyChanged.Should().BeFalse();
            var stored = await StoredAsync("k1");
            stored!.Resources.Single().Value.Should().Be("Hello");
            stored.LastUpdateDate.Should().NotBe(StoredDate);
        }

        [Fact]
        public async Task H7_the_comparison_ignores_sub_millisecond_ticks_and_the_date_kind()
        {
            await StoreAsync("k1", "greeting");
            // Same instant, a few ticks past the millisecond, and as local time.
            var expected = StoredDate.AddTicks(4000).ToLocalTime();

            (await _service.SaveKeyAsync(Save("k1", "greeting", "Hello", expected))).Success.Should().BeTrue();
        }

        [Fact]
        public async Task C3_a_save_with_a_stale_date_is_refused_and_writes_nothing_no_timeline_and_no_publish()
        {
            await StoreAsync("k1", "greeting", "B's text", StoredDate.AddMinutes(2));

            var result = await _service.SaveKeyAsync(Save("k1", "greeting", "A's text", StoredDate, publish: true));

            result.KeyChanged.Should().BeTrue();
            result.Success.Should().BeFalse();
            (await StoredAsync("k1"))!.Resources.Single().Value.Should().Be("B's text");
            _timeline.Verify(t => t.SaveKeyTimelineAsync(It.IsAny<KeyTimeline>()), Times.Never);
            _messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<GenerateUilmFilesEvent>>()), Times.Never);
        }

        [Fact]
        public async Task C3_a_key_found_by_name_is_checked_too()
        {
            await StoreAsync("k1", "greeting", "B's text", StoredDate.AddMinutes(2));

            var result = await _service.SaveKeyAsync(Save("", "greeting", "A's text", StoredDate));

            result.KeyChanged.Should().BeTrue();
            (await StoredAsync("k1"))!.Resources.Single().Value.Should().Be("B's text");
        }

        [Fact]
        public async Task C5_a_save_with_a_date_for_a_key_deleted_meanwhile_is_refused_and_never_recreates_it()
        {
            var result = await _service.SaveKeyAsync(Save("gone", "greeting", "Hello", StoredDate));

            result.KeyChanged.Should().BeTrue();
            (await _keys.CountDocumentsAsync(FilterDefinition<BlocksLanguageKey>.Empty)).Should().Be(0);
        }

        [Fact]
        public async Task C4_the_guarded_write_matches_nothing_when_the_key_changed_after_the_check()
        {
            await StoreAsync("k1", "greeting");
            var repoKey = (await StoredAsync("k1"))!;
            repoKey.Resources = new[] { new Resource { Culture = "en-US", Value = "A" } };
            repoKey.LastUpdateDate = DateTime.UtcNow;
            // B writes between A's check and A's write.
            await _keys.UpdateOneAsync(k => k.ItemId == "k1", Builders<BlocksLanguageKey>.Update.Set(k => k.LastUpdateDate, StoredDate.AddSeconds(1)));

            (await _repository.ReplaceKeyIfUnchangedAsync(repoKey, StoredDate)).Should().BeFalse();
            (await StoredAsync("k1"))!.Resources.Single().Value.Should().Be("Stored");
        }

        [Fact]
        public async Task H8_without_the_field_the_last_writer_wins_as_before()
        {
            await StoreAsync("k1", "greeting", "B's text", StoredDate.AddMinutes(2));

            (await _service.SaveKeyAsync(Save("k1", "greeting", "A's text", expected: null))).Success.Should().BeTrue();

            (await StoredAsync("k1"))!.Resources.Single().Value.Should().Be("A's text");
        }

        [Fact]
        public async Task The_field_is_ignored_for_a_new_key_and_for_a_tag_only_save()
        {
            await StoreAsync("k1", "greeting", "Stored", StoredDate.AddMinutes(2));

            var newKey = Save("", "fresh", "New", StoredDate);
            newKey.IsNewKey = true;
            (await _service.SaveKeyAsync(newKey)).Success.Should().BeTrue();

            var tagOnly = Save("k1", "greeting", "ignored", StoredDate);
            tagOnly.GlossaryIdsOnly = true;
            tagOnly.GlossaryIds = new List<string>();
            (await _service.SaveKeyAsync(tagOnly)).Success.Should().BeTrue();

            (await _keys.CountDocumentsAsync(k => k.KeyName == "fresh")).Should().Be(1);
            (await StoredAsync("k1"))!.Resources.Single().Value.Should().Be("Stored");
        }

        [Fact]
        public void ExpectedLastUpdateDate_is_never_stored()
        {
            var map = MongoDB.Bson.Serialization.BsonClassMap.LookupClassMap(typeof(KeyModel));
            map.GetMemberMap(nameof(KeyModel.ExpectedLastUpdateDate)).Should().BeNull();
        }

        // ---- bulk save ----

        [Fact]
        public async Task H9_bulk_entries_with_a_matching_date_are_written_and_stale_ones_refused_independently()
        {
            await StoreAsync("k1", "a");
            await StoreAsync("k2", "b", "B's text", StoredDate.AddMinutes(2));
            await StoreAsync("k3", "c");

            var result = await _service.SaveKeysAsync(new List<KeyModel>
            {
                Save("k1", "a", "A new", StoredDate),
                Save("k2", "b", "stale", StoredDate),
                Save("k3", "c", "no guard", expected: null),
            });

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Be("Bulk save completed with 1 errors out of 3 keys:\nKey 'b' in Module 'm1': expectedLastUpdateDate: KEY_CHANGED");
            (await StoredAsync("k1"))!.Resources.Single().Value.Should().Be("A new");
            (await StoredAsync("k2"))!.Resources.Single().Value.Should().Be("B's text");
            (await StoredAsync("k3"))!.Resources.Single().Value.Should().Be("no guard");
        }

        [Fact]
        public async Task C5_a_bulk_entry_with_a_date_for_a_missing_key_is_refused_and_not_created()
        {
            var result = await _service.SaveKeysAsync(new List<KeyModel> { Save("gone", "x1", "Hello", StoredDate) });

            result.ErrorMessage.Should().Contain("Key 'x1' in Module 'm1': expectedLastUpdateDate: KEY_CHANGED");
            (await _keys.CountDocumentsAsync(FilterDefinition<BlocksLanguageKey>.Empty)).Should().Be(0);
        }

        [Fact]
        public async Task C4_the_bulk_guarded_write_reports_a_key_that_changed_or_vanished_after_the_read()
        {
            await StoreAsync("k1", "a");
            await StoreAsync("k2", "b");
            var writes = new List<(BlocksLanguageKey Key, DateTime ReadLastUpdateDate)>();
            foreach (var id in new[] { "k1", "k2", "k3" })
            {
                var key = await StoredAsync(id) ?? new BlocksLanguageKey { ItemId = id, KeyName = id, ModuleId = "m1" };
                key.Resources = new[] { new Resource { Culture = "en-US", Value = "mine" } };
                key.LastUpdateDate = DateTime.UtcNow;
                writes.Add((key, StoredDate));
            }
            // k2 changes after the read; k3 never existed.
            await _keys.UpdateOneAsync(k => k.ItemId == "k2", Builders<BlocksLanguageKey>.Update.Set(k => k.LastUpdateDate, StoredDate.AddSeconds(5)));

            var failures = await _repository.BulkReplaceKeysIfUnchangedAsync(writes);

            failures.Should().OnlyContain(f => f.IsConflict && f.Message == KeyConcurrency.KeyChanged);
            failures.Select(f => f.Index).Should().Equal(1, 2);
            (await StoredAsync("k1"))!.Resources.Single().Value.Should().Be("mine");
            (await StoredAsync("k2"))!.Resources.Single().Value.Should().Be("Stored");
            (await _keys.CountDocumentsAsync(k => k.ItemId == "k3")).Should().Be(0);
        }
    }
}
