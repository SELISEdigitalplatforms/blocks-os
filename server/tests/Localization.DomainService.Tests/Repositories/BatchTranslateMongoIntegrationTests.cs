using Blocks.Genesis;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Tests.Services.Assistant;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Moq;
using StorageDriver;
using Xunit;
using Xunit.Abstractions;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>
    /// #347 H2, H12, P1, P2 against local MongoDB (EphemeralMongo through Blocks.TestSupport, or BLOCKS_TEST_MONGO_URI):
    /// 1,000 keys in 2 modules with 3 missing languages, translated batched and one at a time (the
    /// <see cref="KeyManagementService.BatchTranslationDisabled"/> seam) over the same fake model answers. The stored keys,
    /// timelines, progress and counts are the same; the model calls and key reads drop.
    /// </summary>
    public sealed class BatchTranslateMongoIntegrationTests : IDisposable
    {
        private const int KeyCount = 1000;
        private static readonly string[] Targets = { "l2", "l3", "l4" };

        private readonly ITestOutputHelper _output;
        private readonly MongoClient _client;
        private readonly string _tenantId = "batch-347-" + Guid.NewGuid().ToString("N");
        private readonly List<string> _databases = new();
        private readonly List<string> _ids;
        private int _keyReads;

        public BatchTranslateMongoIntegrationTests(ITestOutputHelper output)
        {
            _output = output;
            TestBlocksContext.Set(_tenantId);
            var settings = MongoClientSettings.FromConnectionString(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandStartedEvent>(e =>
            {
                if (e.CommandName == "find" && e.Command.TryGetValue("find", out var collection) && collection == "BlocksLanguageKeys")
                    Interlocked.Increment(ref _keyReads);
            });
            _client = new MongoClient(settings);
            var random = new Random(347);
            _ids = Enumerable.Range(0, KeyCount).Select(i => $"key-{i:D4}-{random.Next():X8}").OrderBy(_ => random.Next()).ToList();
        }

        public void Dispose()
        {
            foreach (var database in _databases) _client.DropDatabase(database);
            _client.Dispose();
        }

        private sealed class Run
        {
            public required IMongoDatabase Database { get; init; }
            public required KeyManagementService Service { get; init; }
            public required FakeModelClient Model { get; init; }
            public List<KeyTimeline> Timelines { get; } = new();
        }

        private async Task<Run> NewRunAsync(bool batched)
        {
            var name = "blocks_batch347_" + Guid.NewGuid().ToString("N");
            _databases.Add(name);
            var database = _client.GetDatabase(name);
            await database.GetCollection<BlocksLanguageKey>("BlocksLanguageKeys").InsertManyAsync(_ids.Select((id, i) => new BlocksLanguageKey
            {
                ItemId = id,
                KeyName = "key_" + id,
                ModuleId = i % 2 == 0 ? "m1" : "m2",
                Resources = new[] { new Resource { Culture = "l1", Value = $"Source text {i}" } }
                    .Concat(Targets.Select(t => new Resource { Culture = t, Value = "" })).ToArray(),
                Routes = new List<string>()
            }));
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(database);

            // The same answer for an item on either path, so only the path differs.
            var model = new FakeModelClient { BatchTranslate = source => "X " + source };
            model.SingleHandler = call => Task.FromResult(FakeModelClient.Text("X " + call.SingleSource));
            var assistant = new BatchTestService(new ListLogger<AssistantService>(), BatchTranslationFakes.Config(),
                new Mock<IGlossaryRepository>().Object, BatchTranslationFakes.Cache(), new ManualTimeProvider(), null, model);

            var terminology = new Mock<IGlossaryTerminologyService>();
            terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);
            var serviceProvider = new Mock<IServiceProvider>();
            serviceProvider.Setup(x => x.GetService(typeof(IGlossaryTerminologyService))).Returns(terminology.Object);
            var languages = new Mock<ILanguageManagementService>();
            languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(new List<Language>
            {
                new() { LanguageCode = "l1", LanguageName = "Default language", IsDefault = true },
                new() { LanguageCode = "l2", LanguageName = "Second language" },
                new() { LanguageCode = "l3", LanguageName = "Third language" },
                new() { LanguageCode = "l4", LanguageName = "Fourth language" }
            });
            var timelines = new Mock<IKeyTimelineRepository>();
            var run = new Run
            {
                Database = database,
                Model = model,
                Service = new KeyManagementService(
                    new KeyRepository(provider.Object, NullLogger<KeyRepository>.Instance),
                    timelines.Object,
                    new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                    new Mock<IValidator<KeyModel>>().Object,
                    NullLogger<KeyManagementService>.Instance,
                    languages.Object,
                    new Mock<IModuleManagementService>().Object,
                    new Mock<IMessageClient>().Object,
                    assistant,
                    new Mock<IStorageDriverService>().Object,
                    new StorageHelper(new Mock<ILogger<StorageHelper>>().Object, new Mock<IStorageDriverService>().Object),
                    serviceProvider.Object,
                    new Mock<INotificationService>().Object,
                    new Mock<IGlossaryRepository>().Object)
                {
                    BatchTranslationDisabled = !batched
                }
            };
            timelines.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>()))
                .Callback<List<KeyTimeline>, string>((saved, _) => { lock (run.Timelines) run.Timelines.AddRange(saved); })
                .Returns(Task.CompletedTask);
            return run;
        }

        private static async Task<List<string>> StoredAsync(Run run) =>
            (await run.Database.GetCollection<BlocksLanguageKey>("BlocksLanguageKeys").Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync())
                .OrderBy(k => k.ItemId, StringComparer.Ordinal)
                .Select(k => k.ItemId + "|" + k.ModuleId + "|" + string.Join(";", k.Resources.Select(r => r.Culture + "=" + r.Value))
                    + "|" + (k.GlossaryViolations?.Count ?? 0))
                .ToList();

        private static List<string> TimelineShape(Run run) => run.Timelines
            // The operation id of Translate All is new on each run, so it is left out.
            .Select(t => t.EntityId + "|" + t.LogFrom + "|" + (t.OperationId == null ? "" : "op") + "|"
                + string.Join(";", t.PreviousData?.Resources.Select(r => r.Culture + "=" + r.Value) ?? Array.Empty<string>()) + "|"
                + string.Join(";", t.CurrentData?.Resources.Select(r => r.Culture + "=" + r.Value) ?? Array.Empty<string>()))
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        private async Task<(List<TranslationRunResult?> Results, int Reads)> BulkTranslateAsync(Run run)
        {
            Volatile.Write(ref _keyReads, 0);
            var results = new List<TranslationRunResult?>();
            const int batches = 2;
            for (var index = 0; index < batches; index++)
            {
                var request = new TranslateBlocksLanguageKeysEvent
                {
                    MessageCoRelationId = "cor",
                    ProjectKey = _tenantId,
                    DefaultLanguage = "l1",
                    KeyIds = _ids.Skip(index * KeyCount / batches).Take(KeyCount / batches).ToList(),
                    OperationId = "op-347",
                    BatchCount = batches,
                    BatchIndex = index
                };
                var result = await run.Service.TranslateBlocksLanguageKeys(request);
                results.Add(result);
                results.Add(await run.Service.CompleteTranslateBlocksLanguageKeysBatchAsync(request, result));
            }
            return (results, Volatile.Read(ref _keyReads));
        }

        [Fact]
        public async Task H2_H12_P1_P2_bulk_translate_batched_stores_the_same_keys_timelines_and_progress_with_fewer_calls_and_reads()
        {
            var single = await NewRunAsync(batched: false);
            var (singleResults, singleReads) = await BulkTranslateAsync(single);
            var batched = await NewRunAsync(batched: true);
            var (batchedResults, batchedReads) = await BulkTranslateAsync(batched);

            (await StoredAsync(batched)).Should().Equal(await StoredAsync(single));
            (await StoredAsync(batched)).Should().OnlyContain(k => !k.Contains("=|", StringComparison.Ordinal) && k.Contains("l4=X Source", StringComparison.Ordinal));
            TimelineShape(batched).Should().Equal(TimelineShape(single)).And.HaveCount(KeyCount);
            batchedResults.Should().Equal(singleResults);
            batchedResults[^1].Should().Be(new TranslationRunResult(true, 0, 0, "l1"));
            var progress = await batched.Database.GetCollection<BsonDocument>("BulkTranslateProgress").Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
            var singleProgress = await single.Database.GetCollection<BsonDocument>("BulkTranslateProgress").Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
            progress.Select(Counts).Should().Equal(singleProgress.Select(Counts));

            single.Model.Calls.Should().HaveCount(KeyCount * Targets.Length);
            batched.Model.SingleCalls.Should().BeEmpty();
            batched.Model.BatchCalls.Should().HaveCount(2 * 3 * 2 * 13, "per event batch of 500: 2 modules x 3 languages x ceil(250 / 20)");
            batchedReads.Should().Be(2, "one key read per event batch");
            singleReads.Should().Be(2, "the one key read per event does not depend on batching; before #347 it was one read per key");
            _output.WriteLine($"bulk translate, {KeyCount} keys x {Targets.Length} languages: model calls {single.Model.Calls.Count} -> {batched.Model.Calls.Count}; key reads {batchedReads} (one per event batch; one per key, {KeyCount}, before #347)");
        }

        private static string Counts(BsonDocument document) =>
            string.Join(",", document.Elements.Where(e => e.Value.IsInt32 || e.Value.IsInt64 || e.Value.IsBoolean).Select(e => e.Name + "=" + e.Value));

        [Fact]
        public async Task H1_P1_Translate_All_batched_stores_the_same_keys_and_timelines_with_fewer_calls()
        {
            var single = await NewRunAsync(batched: false);
            var singleResult = await single.Service.ChangeAll(new TranslateAllEvent { MessageCoRelationId = "cor", ProjectKey = _tenantId, DefaultLanguage = "l1" });
            var batched = await NewRunAsync(batched: true);
            var batchedResult = await batched.Service.ChangeAll(new TranslateAllEvent { MessageCoRelationId = "cor", ProjectKey = _tenantId, DefaultLanguage = "l1" });

            batchedResult.Should().Be(singleResult);
            batchedResult.Succeeded.Should().BeTrue();
            (await StoredAsync(batched)).Should().Equal(await StoredAsync(single));
            TimelineShape(batched).Should().Equal(TimelineShape(single));
            single.Model.Calls.Should().HaveCount(KeyCount * Targets.Length);
            batched.Model.SingleCalls.Should().BeEmpty();
            batched.Model.BatchCalls.Count.Should().BeLessThanOrEqualTo(KeyCount * Targets.Length / 20 + 2 * Targets.Length,
                "at most one partly filled batch per language and module on each page");
            _output.WriteLine($"Translate All, {KeyCount} keys x {Targets.Length} languages: model calls {single.Model.Calls.Count} -> {batched.Model.Calls.Count}");
        }
    }
}
