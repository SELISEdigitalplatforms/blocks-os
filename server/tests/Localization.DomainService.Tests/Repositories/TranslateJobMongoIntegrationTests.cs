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
using Moq;
using StorageDriver;
using Xunit;
using Localization.DomainService.Tests.Shared;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>
    /// SPEC5 against local MongoDB (EphemeralMongo through Blocks.TestSupport, or BLOCKS_TEST_MONGO_URI): Translate All
    /// keyset paging while keys change (H2–H5, C11, C15) and the idempotent per-batch progress of a split bulk
    /// translate (C6–C9, H12, legacy counters).
    /// </summary>
    public sealed class TranslateJobMongoIntegrationTests : IDisposable
    {
        private const int _pageSize = 1000;
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec5_" + Guid.NewGuid().ToString("N");
        private readonly string _tenantId = "spec5-tenant-" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly IMongoCollection<BlocksLanguageKey> _keys;
        private readonly IMongoCollection<BsonDocument> _progress;
        private readonly Mock<IDbContextProvider> _provider = new();

        public TranslateJobMongoIntegrationTests()
        {
            TestBlocksContext.Set(_tenantId);
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            _keys = _database.GetCollection<BlocksLanguageKey>("BlocksLanguageKeys");
            _progress = _database.GetCollection<BsonDocument>("BulkTranslateProgress");
            _provider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private KeyRepository KeyRepo() => new(_provider.Object, NullLogger<KeyRepository>.Instance);

        private static BlocksLanguageKey Key(string itemId, string moduleId = "m1") => new()
        {
            ItemId = itemId,
            KeyName = "key_" + itemId,
            ModuleId = moduleId,
            Resources = new[] { new Resource { Culture = "en-US", Value = "Text " + itemId }, new Resource { Culture = "de-DE", Value = "" } },
            Routes = new List<string>()
        };

        /// <summary>Random ids, inserted in random order: insertion order and _id order differ, as in real tenants.</summary>
        private async Task<List<string>> SeedAsync(int count, string moduleId = "m1")
        {
            var ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid().ToString()).ToList();
            await _keys.InsertManyAsync(ids.Select(id => Key(id, moduleId)));
            return ids;
        }

        /// <summary>
        /// The ChangeAll page loop over the real repository, with <paramref name="betweenPages"/> run after each page
        /// is processed and before the next is read. Returns every visited id (with repeats) and the number of reads.
        /// </summary>
        private async Task<(List<string> Visited, int Reads)> PageAllAsync(string? moduleId, Func<int, List<BlocksLanguageKey>, Task>? betweenPages = null)
        {
            var repo = KeyRepo();
            var visited = new List<string>();
            var reads = 0;
            string? after = null;
            while (true)
            {
                var page = await repo.GetUilmResourceKeysAfterAsync(after, _pageSize, moduleId);
                reads++;
                if (page.Count == 0) break;
                visited.AddRange(page.Select(k => k.ItemId));
                if (betweenPages != null) await betweenPages(reads, page);
                if (page.Count < _pageSize) break;
                after = page[^1].ItemId;
            }
            return (visited, reads);
        }

        // ---- Issue 11: stable paging ----

        [Fact]
        public async Task H2_H3_H5_keyset_paging_visits_2500_keys_exactly_once_while_each_page_is_rewritten()
        {
            var ids = await SeedAsync(2500);
            var repo = KeyRepo();

            var (visited, reads) = await PageAllAsync("m1", async (_, page) =>
            {
                // The job's own write-back, with values that grow the documents.
                foreach (var key in page)
                {
                    key.Resources = key.Resources.Select(r => r.Culture == "de-DE" ? new Resource { Culture = "de-DE", Value = new string('x', 500) } : r).ToArray();
                    key.LastUpdateDate = DateTime.UtcNow;
                }
                await repo.UpdateUilmResourceKeysForChangeAll(page);
            });

            visited.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(ids);
            visited.Should().BeInAscendingOrder(StringComparer.Ordinal);
            reads.Should().Be(3, "1,000 + 1,000 + 500: the short last page ends the loop without another read");
        }

        [Fact]
        public async Task C15_a_key_deleted_from_page_1_before_page_2_is_read_does_not_make_page_2_lose_its_first_key()
        {
            var ids = (await SeedAsync(2500)).OrderBy(id => id, StringComparer.Ordinal).ToList();
            var deleted = ids[10];

            var (visited, _) = await PageAllAsync("m1", async (read, _) =>
            {
                if (read == 1) await _keys.DeleteOneAsync(k => k.ItemId == deleted);
            });

            visited.Should().OnlyHaveUniqueItems();
            visited.Should().Contain(ids[_pageSize], "the first key of page 2 is still visited");
            visited.Should().BeEquivalentTo(ids, "the deleted key was visited on page 1 and no other key is skipped");
        }

        [Fact]
        public async Task C15_proof_the_pre_change_unsorted_skip_limit_paging_loses_the_first_key_of_page_2()
        {
            await SeedAsync(2500);
            // The pre-change query: Find(filter).Skip(page * size).Limit(size), no sort (natural order).
            var page1 = await _keys.Find(k => k.ModuleId == "m1").Skip(0).Limit(_pageSize).ToListAsync();
            var expectedFirstOfPage2 = (await _keys.Find(k => k.ModuleId == "m1").Skip(_pageSize).Limit(1).FirstAsync()).ItemId;
            await _keys.DeleteOneAsync(k => k.ItemId == page1[10].ItemId);

            var page2 = await _keys.Find(k => k.ModuleId == "m1").Skip(_pageSize).Limit(_pageSize).ToListAsync();

            page2.Select(k => k.ItemId).Should().NotContain(expectedFirstOfPage2, "skip/limit shifts by one after a delete: this is issue 11");
        }

        [Fact]
        public async Task H4_with_a_module_only_that_modules_keys_are_visited()
        {
            var m1 = await SeedAsync(1500, "m1");
            await SeedAsync(700, "m2");

            var (visited, _) = await PageAllAsync("m1");
            var (all, _) = await PageAllAsync(null);

            visited.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(m1);
            all.Should().OnlyHaveUniqueItems().And.HaveCount(2200);
        }

        [Fact]
        public async Task C11_keys_inserted_during_paging_are_visited_at_most_once_and_existing_keys_exactly_once()
        {
            var ids = await SeedAsync(2500);
            var inserted = new List<string>();

            var (visited, _) = await PageAllAsync("m1", async (_, _) =>
            {
                // One id sorting before every key (behind the cursor) and one after every key (ahead of it).
                var before = "0000" + Guid.NewGuid().ToString("N");
                var after = "ffff" + Guid.NewGuid().ToString("N");
                inserted.Add(before);
                inserted.Add(after);
                await _keys.InsertManyAsync(new[] { Key(before), Key(after) });
            });

            visited.Should().OnlyHaveUniqueItems();
            visited.Should().Contain(ids);
            visited.Except(ids).Should().BeSubsetOf(inserted);
            visited.Should().NotContain(inserted.Where(id => id.StartsWith("0000", StringComparison.Ordinal)), "they sort behind the cursor");
        }

        [Fact]
        public async Task H3_ChangeAll_calls_the_AI_exactly_once_per_missing_pair_while_a_concurrent_writer_rewrites_keys()
        {
            var ids = await SeedAsync(2500);
            await SeedAsync(300, "m2");
            var calls = new System.Collections.Concurrent.ConcurrentBag<string>();
            var assistant = new Mock<IAssistantService>();
            var random = new Random(5);
            assistant.Setup(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()))
                .Returns(async (SuggestLanguageRequest request) =>
                {
                    calls.Add(request.SourceText!);
                    if (calls.Count % 100 == 0)
                    {
                        // A user editing another key of the module while the job runs.
                        var other = ids[random.Next(ids.Count)];
                        await _keys.UpdateOneAsync(k => k.ItemId == other, Builders<BlocksLanguageKey>.Update.Set(k => k.Context, "edited " + calls.Count));
                    }
                    return new SuggestionResult { Content = "Übersetzt" };
                });
            var service = Service(assistant.Object);

            var done = await service.ChangeAll(new TranslateAllEvent { MessageCoRelationId = "cor", ProjectKey = _tenantId, DefaultLanguage = "en-US", ModuleId = "m1" });

            done.Succeeded.Should().BeTrue();
            calls.Should().HaveCount(2500).And.OnlyHaveUniqueItems();
            calls.Should().BeEquivalentTo(ids.Select(id => "Text " + id));
            var stored = await _keys.Find(k => k.ModuleId == "m1").ToListAsync();
            stored.Should().OnlyContain(k => k.Resources.Single(r => r.Culture == "de-DE").Value == "Übersetzt");
            (await _keys.CountDocumentsAsync(k => k.ModuleId == "m2" && k.Resources.Any(r => r.Value == "Übersetzt"))).Should().Be(0);
        }

        private KeyManagementService Service(IAssistantService assistant)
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
                new Mock<IKeyTimelineRepository>().Object,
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

        // ---- Issue 12: per-batch progress ----

        private static TranslateBlocksLanguageKeysEvent Batch(int index, string operationId = "op") => new()
        {
            MessageCoRelationId = "cor",
            DefaultLanguage = "en-US",
            KeyIds = new List<string> { "first-" + index },
            OperationId = operationId,
            BatchCount = 3,
            BatchIndex = index
        };

        [Fact]
        public async Task C6_recording_is_idempotent_per_batch_id()
        {
            var repo = KeyRepo();

            var done = new List<int>();
            foreach (var batch in new[] { "b0", "b1", "b1", "b2" })
            {
                done.Add((await repo.RecordBulkTranslateBatchAsync("op", batch, true, 0, 0)).Done);
            }

            done.Should().Equal(1, 2, 2, 3);
            var doc = await _progress.Find(new BsonDocument("_id", "op")).SingleAsync();
            doc["Batches"].AsBsonDocument.Names.Should().BeEquivalentTo("b0", "b1", "b2");
            doc.Contains("Done").Should().BeFalse("no $inc counter is written any more");
            doc["CreateDate"].BsonType.Should().Be(BsonType.DateTime);
        }

        [Fact]
        public async Task C7_the_latest_outcome_of_a_redelivered_batch_wins()
        {
            var repo = KeyRepo();

            (await repo.RecordBulkTranslateBatchAsync("op", "b0", false, 0, 0)).Failed.Should().Be(1);
            var progress = await repo.RecordBulkTranslateBatchAsync("op", "b0", true, 0, 0);

            progress.Should().Be(new BulkTranslateProgress(1, 0, false));
            (await repo.RecordBulkTranslateBatchAsync("op", "b1", false, 0, 0)).Should().Be(new BulkTranslateProgress(2, 1, false));
        }

        [Fact]
        public async Task C8_two_concurrent_completion_claims_succeed_exactly_once()
        {
            for (var run = 0; run < 20; run++)
            {
                var operationId = "op-" + run;
                await KeyRepo().RecordBulkTranslateBatchAsync(operationId, "b0", true, 0, 0);

                var claims = await Task.WhenAll(KeyRepo().TryCompleteBulkTranslateAsync(operationId, "claim-a"), KeyRepo().TryCompleteBulkTranslateAsync(operationId, "claim-b"));

                claims.Count(c => c).Should().Be(1);
            }
        }

        [Fact]
        public async Task C8_a_retried_claim_with_the_same_claim_id_succeeds_again_and_others_still_lose()
        {
            var repo = KeyRepo();
            await repo.RecordBulkTranslateBatchAsync("op", "b0", true, 0, 0);

            // The first attempt was applied on the server; its retry (same claim id) must still see the claim as its own.
            (await repo.TryCompleteBulkTranslateAsync("op", "claim-a")).Should().BeTrue();
            (await repo.TryCompleteBulkTranslateAsync("op", "claim-a")).Should().BeTrue();
            (await repo.TryCompleteBulkTranslateAsync("op", "claim-b")).Should().BeFalse();
            (await repo.TryCompleteBulkTranslateAsync("missing-op", "claim-a")).Should().BeFalse();

            var doc = await _progress.Find(new BsonDocument("_id", "op")).SingleAsync();
            doc["CompletedBy"].AsString.Should().Be("claim-a");
            doc["CompletedAt"].BsonType.Should().Be(BsonType.DateTime);
        }

        [Fact]
        public async Task C8_concurrent_claimers_each_retrying_with_their_own_id_win_exactly_once()
        {
            for (var run = 0; run < 20; run++)
            {
                var operationId = "op-retry-" + run;
                await KeyRepo().RecordBulkTranslateBatchAsync(operationId, "b0", true, 0, 0);

                var first = await Task.WhenAll(KeyRepo().TryCompleteBulkTranslateAsync(operationId, "claim-a"), KeyRepo().TryCompleteBulkTranslateAsync(operationId, "claim-b"));
                var retry = await Task.WhenAll(KeyRepo().TryCompleteBulkTranslateAsync(operationId, "claim-a"), KeyRepo().TryCompleteBulkTranslateAsync(operationId, "claim-b"));

                first.Count(c => c).Should().Be(1);
                retry.Should().Equal(first, "each claimant's retry gets the same answer as its first attempt");
            }
        }

        [Fact]
        public async Task C8_two_concurrent_deliveries_of_the_last_batch_notify_exactly_once()
        {
            var service = Service(new Mock<IAssistantService>().Object);
            await service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(0), new TranslationRunResult(true, 0, 0, "en-US"));
            await service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(1), new TranslationRunResult(true, 0, 0, "en-US"));

            var results = await Task.WhenAll(
                service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 0, 0, "en-US")),
                service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 0, 0, "en-US")));

            results.Count(r => r != null).Should().Be(1);
            results.Single(r => r != null)!.Succeeded.Should().BeTrue();
        }

        [Fact]
        public async Task Example4_and_5_redeliveries_count_once_notify_once_and_a_late_one_creates_no_document()
        {
            var service = Service(new Mock<IAssistantService>().Object);

            var results = new List<bool?>();
            foreach (var index in new[] { 0, 1, 1, 2 })
            {
                results.Add((await service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(index), new TranslationRunResult(true, 0, 0, "en-US")))?.Succeeded);
            }
            var late = await service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(0), new TranslationRunResult(true, 0, 0, "en-US"));

            results.Should().Equal(null, null, null, true);
            late.Should().BeNull();
            var docs = await _progress.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
            docs.Should().ContainSingle();
            docs[0]["Batches"].AsBsonDocument.ElementCount.Should().Be(3);
            docs[0].Contains("CompletedAt").Should().BeTrue();
        }

        [Fact]
        public async Task C9_a_batch_recorded_after_the_completion_claim_keeps_Done_and_reports_Completed()
        {
            var repo = KeyRepo();
            await repo.RecordBulkTranslateBatchAsync("op", "b0", true, 0, 0);
            (await repo.TryCompleteBulkTranslateAsync("op", "claim-a")).Should().BeTrue();

            var progress = await repo.RecordBulkTranslateBatchAsync("op", "b0", true, 0, 0);

            progress.Should().Be(new BulkTranslateProgress(1, 0, true));
            (await repo.TryCompleteBulkTranslateAsync("op", "claim-b")).Should().BeFalse();
            (await _progress.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(1);
        }

        [Fact]
        public async Task Legacy_integer_counters_from_an_older_worker_are_added_to_the_entries()
        {
            await _progress.InsertOneAsync(new BsonDocument { { "_id", "op" }, { "Done", 2 }, { "Failed", 1 }, { "CreateDate", DateTime.UtcNow } });

            var progress = await KeyRepo().RecordBulkTranslateBatchAsync("op", "b2", true, 0, 0);

            progress.Should().Be(new BulkTranslateProgress(3, 1, false));
        }

        [Fact]
        public async Task H12_recording_a_batch_ensures_the_7_day_TTL_index_on_CreateDate()
        {
            await KeyRepo().RecordBulkTranslateBatchAsync("op", "b0", true, 0, 0);
            await BulkTranslateProgressIndexInitializer.EnsureStarted(_tenantId, _progress, NullLogger.Instance);

            var indexes = await (await _progress.Indexes.ListAsync()).ToListAsync();
            var ttl = indexes.Should().ContainSingle(i => i["name"] == "CreateDate_ttl").Subject;
            ttl["key"].AsBsonDocument.ToJson().Should().Be(new BsonDocument("CreateDate", 1).ToJson());
            ttl["expireAfterSeconds"].ToInt64().Should().Be(7 * 24 * 3600);
        }
    }
}
