#pragma warning disable CA2007 // Test code: awaits keep xUnit's context (xUnit1030 forbids ConfigureAwait(false)).
using System.Diagnostics;
using Blocks.Genesis;
using Blocks.TestSupport;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;
using Xunit;
using Xunit.Abstractions;
using GlossaryModel = Localization.DomainService.Services.Glossary;
using ModuleModel = Localization.DomainService.Services.Module;
using TestBlocksContext = Localization.DomainService.Tests.Shared.TestBlocksContext;

namespace Localization.DomainService.Tests.Services.Glossary
{
    /// <summary>Runs only when BLOCKS_GLOSSARY_HISTORY_PERF=1: seeding 50,000 history entries takes a while.</summary>
    internal sealed class GlossaryHistoryPerfFactAttribute : FactAttribute
    {
        public GlossaryHistoryPerfFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("BLOCKS_GLOSSARY_HISTORY_PERF") != "1")
                Skip = "Set BLOCKS_GLOSSARY_HISTORY_PERF=1 to run the glossary history benchmark.";
        }
    }

    /// <summary>
    /// SPEC40 section 5. Every write path runs twice against an ephemeral MongoDB: without the recorder (the behaviour
    /// before SPEC40, the P0 baseline) and with it. Each measurement is 20 warm-up runs then 200 measured runs, and
    /// reports p50 and p95; the reads are measured against 50,000 entries. The validator and the key repository are
    /// test doubles in both arms, so the difference is the history work alone. Run in Release:
    /// <c>BLOCKS_GLOSSARY_HISTORY_PERF=1 dotnet test server/tests/Localization.DomainService.Tests -c Release --filter "Category=GlossaryHistoryPerf"</c>.
    /// </summary>
    [Trait("Category", "GlossaryHistoryPerf")]
    public sealed class GlossaryHistoryBenchmarkTests : IDisposable
    {
        private const int WarmUp = 20;
        private const int Runs = 200;

        private readonly ITestOutputHelper _output;
        private readonly MongoClient _client;
        private readonly string _tenant = "spec40-perf-" + Guid.NewGuid().ToString("N");
        private readonly string _database = "blocks_spec40_perf_" + Guid.NewGuid().ToString("N")[..12];
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly Mock<IValidator<GlossaryModel>> _validator = new();
        private readonly Mock<IKeyRepository> _keys = new();
        private readonly GlossaryRepository _glossaries;
        private readonly GlossaryHistoryRepository _history;

        public GlossaryHistoryBenchmarkTests(ITestOutputHelper output)
        {
            _output = output;
            _client = new MongoClient(MongoIntegrationFixture.ConnectionString);
            _provider.Setup(p => p.GetDatabase(_tenant)).Returns(_client.GetDatabase(_database));
            _provider.Setup(p => p.GetDatabase(It.Is<string>(t => t != _tenant))).Returns(_client.GetDatabase(_database + "_root"));
            _validator.Setup(v => v.ValidateAsync(It.IsAny<GlossaryModel>(), default)).ReturnsAsync(new ValidationResult());
            _keys.Setup(k => k.RemoveGlossaryIdFromKeysAsync(It.IsAny<string>())).ReturnsAsync(1000);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["RootTenantId"] = "root" }).Build();
            _glossaries = new GlossaryRepository(_provider.Object);
            _history = new GlossaryHistoryRepository(_provider.Object, configuration);
            TestBlocksContext.Set(_tenant, "perf-user");
        }

        public void Dispose()
        {
            _client.DropDatabase(_database);
            _client.DropDatabase(_database + "_root");
            _client.Dispose();
        }

        private GlossaryManagementService Glossaries(bool recorded) =>
            new(_validator.Object, NullLogger<GlossaryManagementService>.Instance, _glossaries, _keys.Object, null, null,
                recorded ? new GlossaryHistoryRecorder(_history, NullLogger<GlossaryHistoryRecorder>.Instance) : null);

        private readonly RecordingLogger<ModuleManagementService> _moduleLogger = new();

        /// <summary>A module repository that finds every module id (TagGlossary refuses an unknown module).</summary>
        private static IModuleRepository ExistingModules()
        {
            var modules = new Mock<IModuleRepository>();
            modules.Setup(m => m.GetByIdAsync(It.IsAny<string>())).ReturnsAsync((string id) => new BlocksLanguageModule { ItemId = id, ModuleName = id });
            return modules.Object;
        }

        private ModuleManagementService Modules(bool recorded) =>
            new(Mock.Of<IValidator<ModuleModel>>(), ExistingModules(), _moduleLogger,
                _glossaries, _keys.Object, Mock.Of<IKeyTimelineRepository>(),
                glossaryHistoryRecorder: recorded ? new GlossaryHistoryRecorder(_history, NullLogger<GlossaryHistoryRecorder>.Instance) : null);

        private sealed record Timing(double P50, double P95);

        private static async Task<Timing> MeasureAsync(Func<int, Task> run)
        {
            for (var i = 0; i < WarmUp; i++) await run(-1 - i);
            var times = new List<double>(Runs);
            for (var i = 0; i < Runs; i++)
            {
                var watch = Stopwatch.StartNew();
                await run(i);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            return new Timing(times[Runs / 2], times[(int)Math.Ceiling(Runs * 0.95) - 1]);
        }

        private void Report(string name, Timing baseline, Timing branch, double budgetMs)
        {
            _output.WriteLine($"| {name} | {baseline.P50:F1} / {baseline.P95:F1} | {branch.P50:F1} / {branch.P95:F1} | +{branch.P95 - baseline.P95:F1} ms (budget +{budgetMs} ms) |");
        }

        private async Task<List<string>> SeedTermsAsync(int count)
        {
            var service = Glossaries(false);
            for (var i = 0; i < count; i++)
                (await service.SaveGlossaryAsync(new GlossaryModel { Name = $"Term {i:D5}", ModuleIds = new List<string>(), Translations = new() { new() { Language = "de-DE", Value = $"Wert {i}" } } })).Success.Should().BeTrue();
            return (await _glossaries.GetAllEntitiesAsync(_tenant)).Select(g => g.ItemId).ToList();
        }

        private async Task<long> HistoryCountAsync() =>
            await _client.GetDatabase(_database).GetCollection<GlossaryHistoryEntry>(GlossaryHistoryRepository.CollectionName).CountDocumentsAsync(FilterDefinition<GlossaryHistoryEntry>.Empty);

        [GlossaryHistoryPerfFact]
        public async Task Write_paths_stay_within_the_section_5_budgets()
        {
            var ids = await SeedTermsAsync(2000);
            _output.WriteLine("| Operation | Baseline p50 / p95 (ms) | Branch p50 / p95 (ms) | Delta p95 |");
            _output.WriteLine("|---|---|---|---|");

            // Update with 3 fields changed: one extra insert per save.
            async Task<Timing> UpdateAsync(bool recorded)
            {
                var service = Glossaries(recorded);
                return await MeasureAsync(async i =>
                {
                    var id = ids[Math.Abs(i) % ids.Count];
                    var stored = await _glossaries.GetStoredByIdAsync(id);
                    (await service.SaveGlossaryAsync(new GlossaryModel
                    {
                        ItemId = id,
                        Name = stored!.Name,
                        ModuleIds = stored.ModuleIds,
                        // Each arm writes its own values, so every save of both arms changes 3 fields.
                        Context = $"definition {i} {recorded}",
                        AdditionalNote = $"note {i} {recorded}",
                        Translations = new() { new() { Language = "de-DE", Value = $"Wert {i} {recorded}" } }
                    })).Success.Should().BeTrue();
                });
            }
            var before = await HistoryCountAsync();
            var updateBaseline = await UpdateAsync(false);
            (await HistoryCountAsync()).Should().Be(before);
            var updateBranch = await UpdateAsync(true);
            (await HistoryCountAsync()).Should().Be(before + WarmUp + Runs, "exactly one insert per changed save");
            Report("Save, 3 fields changed", updateBaseline, updateBranch, 20);
            (updateBranch.P95 - updateBaseline.P95).Should().BeLessThanOrEqualTo(20);

            // A save that changes nothing: no history write.
            async Task<Timing> NoOpAsync(bool recorded)
            {
                var service = Glossaries(recorded);
                var id = ids[0];
                return await MeasureAsync(async _ =>
                {
                    var stored = await _glossaries.GetStoredByIdAsync(id);
                    (await service.SaveGlossaryAsync(GlossaryMapper.ToDto(stored!))).Success.Should().BeTrue();
                });
            }
            var noOpBaseline = await NoOpAsync(false);
            before = await HistoryCountAsync();
            var noOpBranch = await NoOpAsync(true);
            (await HistoryCountAsync()).Should().Be(before, "a save that changes nothing writes no history");
            Report("Save, nothing changed", noOpBaseline, noOpBranch, 5);
            (noOpBranch.P95 - noOpBaseline.P95).Should().BeLessThanOrEqualTo(5);

            // Restore: only the POST Glossary/Restore call is timed; the edit that gives it something to restore and
            // the read of the entry id happen outside the measurement.
            var restoreService = new GlossaryHistoryService(_history, _glossaries, Glossaries(true));
            var editor = Glossaries(true);
            var restoreTarget = ids[1];
            var first = await _glossaries.GetStoredByIdAsync(restoreTarget);
            await editor.SaveGlossaryAsync(new GlossaryModel { ItemId = restoreTarget, Name = first!.Name, ModuleIds = first.ModuleIds, Context = "first edit" });
            var restoreTimes = new List<double>(Runs);
            for (var i = -WarmUp; i < Runs; i++)
            {
                var stored = await _glossaries.GetStoredByIdAsync(restoreTarget);
                await editor.SaveGlossaryAsync(new GlossaryModel { ItemId = restoreTarget, Name = stored!.Name, ModuleIds = stored.ModuleIds, Context = $"edit {i}" });
                var page = await restoreService.GetHistoryAsync(new GlossaryHistoryQuery { GlossaryId = restoreTarget, PageSize = 2 });
                var version = stored.Version + 1;

                var watch = Stopwatch.StartNew();
                var restored = await restoreService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = page.Items[1].ItemId, Version = version });
                var elapsed = watch.Elapsed.TotalMilliseconds;

                restored.Outcome.Should().Be(RestoreGlossaryOutcome.Restored, string.Join(" | ", restored.Errors.Values));
                if (i >= 0) restoreTimes.Add(elapsed);
            }
            restoreTimes.Sort();
            var restoreBranch = new Timing(restoreTimes[Runs / 2], restoreTimes[(int)Math.Ceiling(Runs * 0.95) - 1]);
            _output.WriteLine($"| Restore | Save {updateBaseline.P50:F1} / {updateBaseline.P95:F1} | {restoreBranch.P50:F1} / {restoreBranch.P95:F1} | +{restoreBranch.P95 - updateBaseline.P95:F1} ms over the Save baseline (budget +50 ms) |");
            (restoreBranch.P95 - updateBaseline.P95).Should().BeLessThanOrEqualTo(50);

            // Delete of a term tagged on 1,000 keys (the key untag is the same double in both arms).
            async Task<Timing> DeleteAsync(bool recorded, string prefix)
            {
                var service = Glossaries(recorded);
                var seed = Glossaries(false);
                for (var i = 0; i < WarmUp + Runs; i++)
                {
                    var glossary = new GlossaryModel { Name = $"{prefix} {i:D4}" };
                    await seed.SaveGlossaryAsync(glossary);
                }
                var created = (await _glossaries.GetAllEntitiesAsync(_tenant)).Where(g => g.Name.StartsWith(prefix, StringComparison.Ordinal)).Select(g => g.ItemId).ToList();
                var next = 0;
                return await MeasureAsync(async _ => (await service.DeleteGlossaryAsync(new DeleteGlossaryRequest { ItemId = created[next++] })).IsSuccess.Should().BeTrue());
            }
            var deleteBaseline = await DeleteAsync(false, "DelA");
            var deleteBranch = await DeleteAsync(true, "DelB");
            Report("Delete, 1,000 keys", deleteBaseline, deleteBranch, 20);
            (deleteBranch.P95 - deleteBaseline.P95).Should().BeLessThanOrEqualTo(20);

            // TagGlossary: 100 glossaries change scope in one call (alternating between two id sets).
            async Task<Timing> TagAsync(bool recorded, string moduleId)
            {
                var service = Modules(recorded);
                var setA = ids.Skip(100).Take(100).ToList();
                var setB = ids.Skip(200).Take(100).ToList();
                return await MeasureAsync(async i =>
                {
                    var tagged = await service.TagGlossaryAsync(new TagGlossaryRequest { ModuleId = moduleId, GlossaryIds = i % 2 == 0 ? setA : setB });
                    tagged.IsSuccess.Should().BeTrue(string.Join(" | ", _moduleLogger.Entries.Select(e => e.Message + " " + e.Exception?.Message)));
                });
            }
            var tagBaseline = await TagAsync(false, "perf-m1");
            var tagBranch = await TagAsync(true, "perf-m2");
            Report("TagGlossary, 100 glossaries", tagBaseline, tagBranch, 100);
            (tagBranch.P95 - tagBaseline.P95).Should().BeLessThanOrEqualTo(100);

            // Import apply: 1,000 rows per arm through the import origin, as the transfer import sends them. The arms
            // alternate in rounds of 100 rows, so both see the same collection growth (every save reads all glossaries
            // for the same-term check) and the same machine conditions.
            var baselineImport = Glossaries(false);
            var branchImport = Glossaries(true);
            var baselineOrigin = GlossaryChangeOrigin.NewImport();
            var branchOrigin = GlossaryChangeOrigin.NewImport();
            double importBaseline = 0, importBranch = 0;
            for (var round = 0; round < 10; round++)
            {
                var watch = Stopwatch.StartNew();
                for (var i = 0; i < 100; i++)
                    (await baselineImport.SaveGlossaryAsync(new GlossaryModel { Name = $"ImpA {round:D2} {i:D3}" }, baselineOrigin)).Success.Should().BeTrue();
                importBaseline += watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                for (var i = 0; i < 100; i++)
                    (await branchImport.SaveGlossaryAsync(new GlossaryModel { Name = $"ImpB {round:D2} {i:D3}" }, branchOrigin)).Success.Should().BeTrue();
                importBranch += watch.Elapsed.TotalMilliseconds;
            }
            _output.WriteLine($"| Import apply, 1,000 rows | {importBaseline:F0} ms | {importBranch:F0} ms | x{importBranch / importBaseline:F2} (budget x1.10) |");
            (importBranch / importBaseline).Should().BeLessThanOrEqualTo(1.10);

            var largest = await _client.GetDatabase(_database).GetCollection<MongoDB.Bson.BsonDocument>(GlossaryHistoryRepository.CollectionName)
                .Aggregate().Project(new MongoDB.Bson.BsonDocument("size", new MongoDB.Bson.BsonDocument("$bsonSize", "$$ROOT")))
                .SortByDescending(d => d["size"]).Limit(1).FirstAsync();
            _output.WriteLine($"Largest history entry: {largest["size"].ToInt32()} bytes");
            largest["size"].ToInt32().Should().BeLessThan(1024 * 1024);
        }

        [GlossaryHistoryPerfFact]
        public async Task History_reads_stay_within_the_section_5_budgets_with_50000_entries()
        {
            var collection = _client.GetDatabase(_database).GetCollection<GlossaryHistoryEntry>(GlossaryHistoryRepository.CollectionName);
            var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var snapshot = new GlossarySnapshot { Name = "Term", SchemaVersion = 2, Status = GlossaryStatus.Draft, Translations = new() { new() { Language = "de-DE", Value = "Wert" } } };
            var batch = new List<GlossaryHistoryEntry>();
            for (var i = 0; i < 50_000; i++)
            {
                var glossaryId = i % 50 == 0 ? "g-hot" : $"g-{i % 2000}";
                batch.Add(new GlossaryHistoryEntry
                {
                    ItemId = Guid.NewGuid().ToString(),
                    GlossaryId = glossaryId,
                    GlossaryName = "Term",
                    Action = (i % 7) switch { 0 => GlossaryHistoryActions.Created, 1 => GlossaryHistoryActions.Deleted, 2 => GlossaryHistoryActions.ModuleAdded, _ => GlossaryHistoryActions.Updated },
                    Source = GlossaryHistorySources.Save,
                    OperationId = Guid.NewGuid().ToString(),
                    UserId = $"u{i % 20}",
                    CreateDate = start.AddMinutes(i),
                    Before = snapshot,
                    After = snapshot,
                    ChangedFields = i % 5 == 0 ? new() { "status" } : new() { "translations.de-DE.value" },
                    StatusBefore = "draft",
                    StatusAfter = i % 10 == 0 ? "approved" : "draft"
                });
                if (batch.Count == 5000) { await collection.InsertManyAsync(batch); batch.Clear(); }
            }
            await MongoIndexEnsurer.EnsureAsync(_client.GetDatabase(_database), GlossaryHistoryRepository.CollectionName, GlossaryHistoryRepository.Indexes, NullLogger.Instance);
            var service = new GlossaryHistoryService(_history, _glossaries, Mock.Of<IGlossaryManagementService>());

            var term = await MeasureAsync(i => service.GetHistoryAsync(new GlossaryHistoryQuery { GlossaryId = "g-hot", PageSize = 20, PageNumber = Math.Abs(i) % 10 }));
            _output.WriteLine($"| History, one term (1,000 entries) | {term.P50:F1} / {term.P95:F1} ms | budget p95 ≤ 150 ms |");
            term.P95.Should().BeLessThanOrEqualTo(150);

            var queries = new[]
            {
                new GlossaryHistoryQuery { PageSize = 20 },
                new GlossaryHistoryQuery { Actions = new[] { GlossaryHistoryActions.Deleted }, PageSize = 20 },
                new GlossaryHistoryQuery { UserId = "u3", PageSize = 20 },
                new GlossaryHistoryQuery { StatusChangesOnly = true, PageSize = 20 },
                new GlossaryHistoryQuery { From = start.AddDays(5), To = start.AddDays(10), PageSize = 20 },
                new GlossaryHistoryQuery { Actions = new[] { GlossaryHistoryActions.Updated }, UserId = "u4", StatusChangesOnly = true, From = start, To = start.AddDays(30), PageSize = 50 }
            };
            foreach (var query in queries)
            {
                var project = await MeasureAsync(_ => service.GetHistoryAsync(query));
                _output.WriteLine($"| History, project (actions={string.Join(',', query.Actions ?? Array.Empty<string>())}, user={query.UserId}, statusOnly={query.StatusChangesOnly}, range={query.From.HasValue}) | {project.P50:F1} / {project.P95:F1} ms | budget p95 ≤ 300 ms |");
                project.P95.Should().BeLessThanOrEqualTo(300);
            }
        }
    }
}
