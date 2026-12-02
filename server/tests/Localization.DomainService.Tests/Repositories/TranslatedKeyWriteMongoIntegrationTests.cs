using System.Collections.Concurrent;
using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Moq;
using StorageDriver;
using Xunit;
using Localization.DomainService.Tests.Shared;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>
    /// SPEC4 against local MongoDB (EphemeralMongo through Blocks.TestSupport, or BLOCKS_TEST_MONGO_URI): the guarded
    /// translation write-back <see cref="KeyRepository.UpdateTranslatedKeysAsync"/> (H1, C1, C2, C7, C11, C13, C15),
    /// Translate All with keys edited and deleted while its AI calls run (Examples 2 and 3), and the skipped total of a
    /// split bulk translate with a redelivered batch (H10, Example 7).
    /// </summary>
    public sealed class TranslatedKeyWriteMongoIntegrationTests : IDisposable
    {
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec4_" + Guid.NewGuid().ToString("N");
        private readonly string _tenantId = "spec4-tenant-" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly IMongoCollection<BlocksLanguageKey> _keys;
        private readonly IMongoCollection<BsonDocument> _rawKeys;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly ConcurrentQueue<(string Command, string Collection)> _commands = new();
        private Action<CommandStartedEvent>? _beforeCommand;

        private static readonly DateTime _readTime = new(2026, 11, 20, 10, 0, 0, 250, DateTimeKind.Utc);

        public TranslatedKeyWriteMongoIntegrationTests()
        {
            TestBlocksContext.Set(_tenantId);
            var settings = MongoClientSettings.FromConnectionString(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandStartedEvent>(e =>
            {
                if (e.DatabaseNamespace?.DatabaseName != _databaseName) return;
                var collection = e.Command.TryGetValue(e.CommandName, out var target) && target.IsString ? target.AsString : "";
                _commands.Enqueue((e.CommandName, collection));
                _beforeCommand?.Invoke(e);
            });
            _client = new MongoClient(settings);
            _database = _client.GetDatabase(_databaseName);
            _database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            _keys = _database.GetCollection<BlocksLanguageKey>("BlocksLanguageKeys");
            _rawKeys = _database.GetCollection<BsonDocument>("BlocksLanguageKeys");
            _provider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private KeyRepository KeyRepo() => new(_provider.Object, NullLogger<KeyRepository>.Instance);

        private static BlocksLanguageKey Key(string itemId, string german = "", List<KeyGlossaryViolation>? violations = null) => new()
        {
            ItemId = itemId,
            KeyName = "key_" + itemId,
            ModuleId = "m1",
            LastUpdateDate = _readTime,
            Resources = new[] { new Resource { Culture = "en-US", Value = "Save " + itemId }, new Resource { Culture = "de-DE", Value = german } },
            Routes = new List<string>(),
            GlossaryViolations = violations
        };

        private static KeyGlossaryViolation Violation(string culture, string glossaryId) => new()
        {
            Culture = culture,
            GlossaryId = glossaryId,
            Term = "Workspace",
            Kind = "MissingTranslation",
            DetectedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        /// <summary>The key as the job holds it after translating: German filled in, read timestamp unchanged.</summary>
        private static TranslatedKeyWrite Translated(BlocksLanguageKey read, string german = "Speichern", params string[] violationCultures)
        {
            var key = Key(read.ItemId, german, read.GlossaryViolations?.ToList());
            key.ModuleId = "stale-module";
            key.KeyName = "stale-name";
            key.IsPartiallyTranslated = true;
            return new TranslatedKeyWrite(key, read.LastUpdateDate, violationCultures);
        }

        private static async Task WaitForNextMillisecondAsync()
        {
            var start = KeyRepository.TruncateToMilliseconds(DateTime.UtcNow);
            while (KeyRepository.TruncateToMilliseconds(DateTime.UtcNow) == start)
                await Task.Delay(1);
        }

        private async Task<BlocksLanguageKey> StoredAsync(string id) => await _keys.Find(k => k.ItemId == id).SingleAsync();

        private List<(string Command, string Collection)> KeyCommands() =>
            _commands.Where(c => c.Collection == "BlocksLanguageKeys").ToList();

        // ---- H1, C7 (WriteTime), C15: no conflict ----

        [Fact]
        public async Task H1_C15_an_unchanged_key_is_written_with_a_new_LastUpdateDate_in_one_bulk_write_without_a_read_back()
        {
            var read = Key("k1");
            await _keys.InsertOneAsync(read);
            _commands.Clear();
            var before = DateTime.UtcNow.AddSeconds(-1);

            var result = await KeyRepo().UpdateTranslatedKeysAsync(new[] { Translated(read) });
            var commands = KeyCommands().Select(c => c.Command).ToList();

            result.WrittenIds.Should().Equal("k1");
            result.SkippedIds.Should().BeEmpty();
            commands.Should().Equal(new[] { "update" }, "one bulk write and no read-back when every key matched");
            result.WriteTime.Should().BeAfter(before).And.BeBefore(DateTime.UtcNow.AddSeconds(1));
            result.WriteTime.Ticks.Should().Be(result.WriteTime.Ticks - result.WriteTime.Ticks % TimeSpan.TicksPerMillisecond);
            var stored = await StoredAsync("k1");
            stored.LastUpdateDate.Should().Be(result.WriteTime);
            stored.Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("Speichern");
            stored.IsPartiallyTranslated.Should().BeTrue();
            stored.ModuleId.Should().Be("m1", "the write never sets ModuleId");
            stored.KeyName.Should().Be("key_k1", "the write never sets KeyName");
        }

        // ---- C1: changed since read ----

        [Fact]
        public async Task C1_a_key_saved_by_a_user_after_the_read_is_skipped_and_left_untouched()
        {
            var read = Key("k1");
            await _keys.InsertOneAsync(read);
            var userTime = _readTime.AddSeconds(5);
            await _keys.UpdateOneAsync(k => k.ItemId == "k1", Builders<BlocksLanguageKey>.Update
                .Set(k => k.Resources, new[] { new Resource { Culture = "en-US", Value = "Save k1" }, new Resource { Culture = "de-DE", Value = "Sichern" } })
                .Set(k => k.LastUpdateDate, userTime));

            var result = await KeyRepo().UpdateTranslatedKeysAsync(new[] { Translated(read) });

            result.WrittenIds.Should().BeEmpty();
            result.SkippedIds.Should().Equal("k1");
            var stored = await StoredAsync("k1");
            stored.Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("Sichern");
            stored.LastUpdateDate.Should().Be(userTime);
        }

        [Fact]
        public async Task C1_a_key_moved_after_the_read_keeps_its_new_module_and_name()
        {
            var read = Key("k1");
            await _keys.InsertOneAsync(read);
            await KeyRepo().MoveKeysAsync(new[] { "k1" }, "m2");
            // The read-back tells written from skipped by LastUpdateDate == WriteTime (millisecond precision). A move
            // stamped in the same millisecond as the write is indistinguishable (SPEC4 §6 known limits), so let the
            // clock pass that millisecond: the test is about the move, not that coincidence.
            await WaitForNextMillisecondAsync();

            var result = await KeyRepo().UpdateTranslatedKeysAsync(new[] { Translated(read) });

            result.SkippedIds.Should().Equal("k1");
            var stored = await StoredAsync("k1");
            stored.ModuleId.Should().Be("m2");
            stored.KeyName.Should().Be("key_k1");
            stored.Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("");
        }

        [Fact]
        public async Task C1_a_key_moved_in_the_same_millisecond_as_the_write_is_skipped()
        {
            var read = Key("k1");
            await _keys.InsertOneAsync(read);
            using var otherClient = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            var other = otherClient.GetDatabase(_databaseName).GetCollection<BsonDocument>("BlocksLanguageKeys");
            _beforeCommand = e =>
            {
                if (e.CommandName != "update" || !e.Command.Contains("updates")) return;
                _beforeCommand = null;
                // A move lands just before the bulk write and stamps the very millisecond the write will store.
                var writeTime = e.Command["updates"][0]["u"]["$set"][nameof(BlocksLanguageKey.LastUpdateDate)];
                other.UpdateOne(new BsonDocument("_id", "k1"),
                    new BsonDocument("$set", new BsonDocument { { nameof(BlocksLanguageKey.ModuleId), "m2" }, { nameof(BlocksLanguageKey.LastUpdateDate), writeTime } }));
            };

            var result = await KeyRepo().UpdateTranslatedKeysAsync(new[] { Translated(read) });

            result.WrittenIds.Should().BeEmpty("the stored date matches the write time, but the stored values are not this write's");
            result.SkippedIds.Should().Equal("k1");
            var stored = await StoredAsync("k1");
            stored.LastUpdateDate.Should().Be(result.WriteTime, "the collision really happened");
            stored.ModuleId.Should().Be("m2");
            stored.Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("");
        }

        // ---- C2: deleted since read ----

        [Fact]
        public async Task C2_a_key_deleted_after_the_read_is_not_recreated()
        {
            var read = Key("k1");
            await _keys.InsertOneAsync(read);
            await _keys.DeleteOneAsync(k => k.ItemId == "k1");

            var result = await KeyRepo().UpdateTranslatedKeysAsync(new[] { Translated(read) });

            result.SkippedIds.Should().Equal("k1");
            (await _keys.CountDocumentsAsync(FilterDefinition<BlocksLanguageKey>.Empty)).Should().Be(0);
        }

        // ---- C7: partial match ----

        [Fact]
        public async Task C7_a_partial_match_is_classified_with_one_read_back_and_WriteTime_is_the_stored_date()
        {
            var keys = Enumerable.Range(0, 5).Select(i => Key("k" + i)).ToList();
            await _keys.InsertManyAsync(keys);
            await _keys.UpdateOneAsync(k => k.ItemId == "k1", Builders<BlocksLanguageKey>.Update.Set(k => k.LastUpdateDate, _readTime.AddMinutes(1)));
            await _keys.DeleteOneAsync(k => k.ItemId == "k3");
            _commands.Clear();

            var result = await KeyRepo().UpdateTranslatedKeysAsync(keys.Select(k => Translated(k)).ToList());

            result.WrittenIds.Should().Equal("k0", "k2", "k4");
            result.SkippedIds.Should().Equal("k1", "k3");
            KeyCommands().Select(c => c.Command).Should().Equal("update", "find");
            foreach (var id in result.WrittenIds)
            {
                (await StoredAsync(id)).LastUpdateDate.Should().Be(result.WriteTime);
            }
            (await StoredAsync("k1")).LastUpdateDate.Should().Be(_readTime.AddMinutes(1));
            (await _keys.CountDocumentsAsync(k => k.ItemId == "k3")).Should().Be(0);
        }

        [Fact]
        public async Task C15_100_conflicts_out_of_1000_keys_take_one_bulk_write_and_one_read_back()
        {
            var keys = Enumerable.Range(0, 1000).Select(i => Key("k" + i.ToString("D4"))).ToList();
            await _keys.InsertManyAsync(keys);
            var conflicting = keys.Where((_, i) => i % 10 == 0).Select(k => k.ItemId).ToList();
            await _keys.UpdateManyAsync(Builders<BlocksLanguageKey>.Filter.In(k => k.ItemId, conflicting),
                Builders<BlocksLanguageKey>.Update.Set(k => k.LastUpdateDate, _readTime.AddSeconds(1)));
            _commands.Clear();

            var result = await KeyRepo().UpdateTranslatedKeysAsync(keys.Select(k => Translated(k)).ToList());

            result.SkippedIds.Should().BeEquivalentTo(conflicting);
            result.WrittenIds.Should().HaveCount(900);
            KeyCommands().Count(c => c.Command == "find").Should().Be(1);
            KeyCommands().Should().OnlyContain(c => c.Command == "update" || c.Command == "find");
        }

        // ---- C11: only the violation cultures of this run are replaced ----

        [Fact]
        public async Task C11_only_the_runs_violation_cultures_are_replaced_and_a_violation_written_meanwhile_survives()
        {
            var read = Key("k1", violations: new List<KeyGlossaryViolation> { Violation("de-DE", "g-old"), Violation("fr-FR", "g-fr-read") });
            await _keys.InsertOneAsync(read);
            // The glossary re-check writes violations between the read and the write without bumping LastUpdateDate.
            await KeyRepo().SetGlossaryViolationsAsync("k1", new List<KeyGlossaryViolation>
            {
                Violation("de-DE", "g-old"), Violation("fr-FR", "g-fr-meanwhile"), Violation("it-IT", "g-it-meanwhile")
            });
            var write = Translated(read, "$Speichern", "de-DE");
            write.Key.GlossaryViolations = new List<KeyGlossaryViolation> { Violation("de-DE", "g-new"), Violation("fr-FR", "g-fr-read") };

            var result = await KeyRepo().UpdateTranslatedKeysAsync(new[] { write });

            result.WrittenIds.Should().Equal("k1");
            var stored = await StoredAsync("k1");
            stored.GlossaryViolations!.Select(v => v.Culture + ":" + v.GlossaryId)
                .Should().BeEquivalentTo("fr-FR:g-fr-meanwhile", "it-IT:g-it-meanwhile", "de-DE:g-new");
            stored.GlossaryViolations!.Single(v => v.Culture == "de-DE").DetectedAt.Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            stored.LastUpdateDate.Should().Be(result.WriteTime);
            stored.IsPartiallyTranslated.Should().BeTrue();
            stored.ModuleId.Should().Be("m1");
        }

        [Theory]
        [InlineData("$Speichern")]
        [InlineData("$concat")]
        [InlineData("$$ROOT")]
        [InlineData("{ $literal: 1 }")]
        public async Task C11_resource_text_starting_with_a_dollar_is_stored_literally_by_the_pipeline_update(string text)
        {
            var read = Key("k1", violations: new List<KeyGlossaryViolation> { Violation("de-DE", "g-old") });
            await _keys.InsertOneAsync(read);

            var write = Translated(read, text, "de-DE");
            write.Key.GlossaryViolations = new List<KeyGlossaryViolation>();

            var result = await KeyRepo().UpdateTranslatedKeysAsync(new[] { write });

            result.WrittenIds.Should().Equal("k1");
            (await StoredAsync("k1")).Resources.Single(r => r.Culture == "de-DE").Value.Should().Be(text);
            (await StoredAsync("k1")).GlossaryViolations.Should().BeEmpty("the run removed the de-DE violations and had none to add");
        }

        [Fact]
        public async Task C11_a_key_without_violation_cultures_keeps_its_stored_violations()
        {
            var read = Key("k1", violations: new List<KeyGlossaryViolation> { Violation("de-DE", "g-old") });
            await _keys.InsertOneAsync(read);
            var write = Translated(read);
            write.Key.GlossaryViolations = new List<KeyGlossaryViolation>();

            await KeyRepo().UpdateTranslatedKeysAsync(new[] { write });

            (await StoredAsync("k1")).GlossaryViolations!.Select(v => v.GlossaryId).Should().Equal("g-old");
        }

        [Fact]
        public async Task C11_a_key_with_no_stored_violations_field_gets_the_runs_violations()
        {
            var read = Key("k1");
            await _keys.InsertOneAsync(read);
            await _rawKeys.UpdateOneAsync(new BsonDocument("_id", "k1"), new BsonDocument("$unset", new BsonDocument("GlossaryViolations", "")));
            var write = Translated(read, "Speichern", "de-DE");
            write.Key.GlossaryViolations = new List<KeyGlossaryViolation> { Violation("de-DE", "g-new") };

            await KeyRepo().UpdateTranslatedKeysAsync(new[] { write });

            (await StoredAsync("k1")).GlossaryViolations!.Select(v => v.GlossaryId).Should().Equal("g-new");
        }

        // ---- C13, duplicates, legacy LastUpdateDate ----

        [Fact]
        public async Task C13_an_empty_list_makes_no_database_call()
        {
            _commands.Clear();

            var result = await KeyRepo().UpdateTranslatedKeysAsync(Array.Empty<TranslatedKeyWrite>());

            result.WrittenIds.Should().BeEmpty();
            result.SkippedIds.Should().BeEmpty();
            _commands.Should().BeEmpty();
            _provider.Verify(x => x.GetDatabase(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task Duplicates_by_ItemId_write_the_last_one()
        {
            var read = Key("k1");
            await _keys.InsertOneAsync(read);

            var result = await KeyRepo().UpdateTranslatedKeysAsync(new[] { Translated(read, "Erste"), Translated(read, "Letzte") });

            result.WrittenIds.Should().Equal("k1");
            (await StoredAsync("k1")).Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("Letzte");
        }

        [Fact]
        public async Task A_key_stored_without_LastUpdateDate_matches_a_default_read()
        {
            await _rawKeys.InsertOneAsync(new BsonDocument
            {
                { "_id", "legacy" },
                { "KeyName", "legacy_key" },
                { "ModuleId", "m1" },
                { "Resources", new BsonArray { new BsonDocument { { "Value", "Save" }, { "Culture", "en-US" }, { "CharacterLength", 4 } } } }
            });
            var read = await StoredAsync("legacy");
            read.LastUpdateDate.Should().Be(default);

            var result = await KeyRepo().UpdateTranslatedKeysAsync(new[] { new TranslatedKeyWrite(Key("legacy", "Speichern"), read.LastUpdateDate, Array.Empty<string>()) });

            result.WrittenIds.Should().Equal("legacy");
            (await StoredAsync("legacy")).LastUpdateDate.Should().Be(result.WriteTime);
        }

        // ---- Examples 2 and 3 end to end: Translate All while a user edits and deletes keys ----

        [Fact]
        public async Task Example2_Example3_Translate_All_keeps_a_concurrent_edit_does_not_recreate_a_deleted_key_and_counts_both()
        {
            await _keys.InsertManyAsync(new[] { Key("k1"), Key("k2"), Key("k3") });
            var timelines = new Mock<IKeyTimelineRepository>();
            var saved = new List<KeyTimeline>();
            timelines.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>()))
                .Callback<List<KeyTimeline>, string>((list, _) => saved.AddRange(list))
                .Returns(Task.CompletedTask);
            var assistant = new Mock<IAssistantService>();
            var edited = 0;
            assistant.Setup(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()))
                .Returns(async (SuggestLanguageRequest _) =>
                {
                    // While the AI calls run (after the read, before the write) the user saves k1 and deletes k2.
                    if (Interlocked.Increment(ref edited) == 1)
                    {
                        await _keys.UpdateOneAsync(k => k.ItemId == "k1", Builders<BlocksLanguageKey>.Update
                            .Set(k => k.Resources, new[] { new Resource { Culture = "en-US", Value = "Save k1" }, new Resource { Culture = "de-DE", Value = "Sichern" } })
                            .Set(k => k.LastUpdateDate, DateTime.UtcNow));
                        await _keys.DeleteOneAsync(k => k.ItemId == "k2");
                    }
                    return new SuggestionResult { Content = "Speichern" };
                });

            var result = await Service(assistant.Object, timelines.Object).ChangeAll(new TranslateAllEvent
            {
                MessageCoRelationId = "cor", ProjectKey = _tenantId, DefaultLanguage = "de-DE", ModuleId = "m1"
            });

            result.Should().Be(new TranslationRunResult(true, 2, 0, "en-US"));
            (await StoredAsync("k1")).Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("Sichern");
            (await _keys.CountDocumentsAsync(k => k.ItemId == "k2")).Should().Be(0);
            var k3 = await StoredAsync("k3");
            k3.Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("Speichern");
            k3.Resources.Single(r => r.Culture == "en-US").Value.Should().Be("Save k3");
            saved.Should().ContainSingle().Which.Should().Match<KeyTimeline>(t => t.EntityId == "k3" && t.CurrentData!.LastUpdateDate == k3.LastUpdateDate);
        }

        // ---- C11, C12: an emptied reserved keyword removes the stored violations of the cultures it emptied ----

        [Fact]
        public async Task C11_C12_Translate_All_emptying_a_reserved_keyword_removes_the_emptied_cultures_violations_only()
        {
            var key = Key("k1", "Speichern", new List<KeyGlossaryViolation> { Violation("en-US", "g-en"), Violation("de-DE", "g-de"), Violation("fr-FR", "g-fr") });
            key.Resources = new[]
            {
                new Resource { Culture = "en-US", Value = "KEY_MISSING" },
                new Resource { Culture = "de-DE", Value = "Speichern" },
                new Resource { Culture = "fr-FR", Value = "" }
            };
            await _keys.InsertOneAsync(key);
            var assistant = new Mock<IAssistantService>();

            var result = await Service(assistant.Object, new Mock<IKeyTimelineRepository>().Object).ChangeAll(new TranslateAllEvent
            {
                MessageCoRelationId = "cor", ProjectKey = _tenantId, DefaultLanguage = "en-US", ModuleId = "m1"
            });

            result.Should().Be(new TranslationRunResult(true, 0, 0, "en-US"));
            assistant.Verify(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()), Times.Never);
            var stored = await StoredAsync("k1");
            stored.Resources.Should().OnlyContain(r => r.Value == "");
            stored.LastUpdateDate.Should().BeAfter(_readTime);
            stored.GlossaryViolations.Should().ContainSingle().Which.Should().Match<KeyGlossaryViolation>(v => v.Culture == "fr-FR" && v.GlossaryId == "g-fr");
        }

        // ---- H10, Example 7: skipped total of a split bulk translate with a redelivered batch ----

        [Fact]
        public async Task H10_Example7_the_skipped_total_counts_a_redelivered_batch_once()
        {
            var service = Service(new Mock<IAssistantService>().Object, new Mock<IKeyTimelineRepository>().Object);
            TranslateBlocksLanguageKeysEvent Batch(int index) => new()
            {
                MessageCoRelationId = "cor", DefaultLanguage = "en-US", KeyIds = new List<string> { "first-" + index },
                OperationId = "op-7", BatchCount = 3, BatchIndex = index
            };

            var results = new List<TranslationRunResult?>
            {
                await service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(0), new TranslationRunResult(true, 0, 0, "en-US")),
                await service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(1), new TranslationRunResult(true, 2, 1, "en-US")),
                await service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(1), new TranslationRunResult(true, 2, 1, "en-US")),
                await service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 1, 0, "en-US"))
            };

            results.Take(3).Should().OnlyContain(r => r == null);
            results[3].Should().Be(new TranslationRunResult(true, 3, 1, "en-US"));
            var progress = await _database.GetCollection<BsonDocument>("BulkTranslateProgress").Find(new BsonDocument("_id", "op-7")).SingleAsync();
            progress["Batches"]["b1"]["Skipped"].AsInt32.Should().Be(2);
            progress["Batches"]["b1"]["NotTranslated"].AsInt32.Should().Be(1);
        }

        private KeyManagementService Service(IAssistantService assistant, IKeyTimelineRepository timelines)
        {
            var languageMock = new Mock<ILanguageManagementService>();
            languageMock.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(new List<Language>
            {
                new() { LanguageCode = "en-US", LanguageName = "English", IsDefault = true },
                new() { LanguageCode = "de-DE", LanguageName = "German" }
            });
            var storageDriver = new Mock<IStorageDriverService>();
            return new KeyManagementService(
                KeyRepo(),
                timelines,
                new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object,
                NullLogger<KeyManagementService>.Instance,
                languageMock.Object,
                new Mock<IModuleManagementService>().Object,
                new Mock<IMessageClient>().Object,
                assistant,
                storageDriver.Object,
                new StorageHelper(new Mock<ILogger<StorageHelper>>().Object, storageDriver.Object),
                new Mock<IServiceProvider>().Object,
                new Mock<INotificationService>().Object,
                new Mock<IGlossaryRepository>().Object);
        }
    }
}
