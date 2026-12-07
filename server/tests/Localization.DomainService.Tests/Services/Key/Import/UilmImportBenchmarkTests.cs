using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using Blocks.Genesis;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.Import;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;
using StorageDriver;
using Xunit;
using Xunit.Abstractions;
using BlocksLanguageKey = Localization.DomainService.Repositories.BlocksLanguageKey;
using KeyModel = Localization.DomainService.Services.Key;
using KeyTimeline = Localization.DomainService.Services.KeyTimeline;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>Runs only when BLOCKS_UILM_IMPORT_PERF=1: each workload takes minutes and a few GB of MongoDB.</summary>
    public sealed class UilmImportPerfTheoryAttribute : TheoryAttribute
    {
        public UilmImportPerfTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable("BLOCKS_UILM_IMPORT_PERF") != "1")
            {
                Skip = "Set BLOCKS_UILM_IMPORT_PERF=1 to run the key import benchmark workloads.";
            }
        }
    }

    /// <summary>
    /// #304 (story #298 rule 7) benchmark of the key import at today's limits (spec §5): for each workload, the analysis
    /// (<c>UilmImportPreview</c>), the apply re-check (<c>UilmImport</c> with the review) and the worker
    /// (<see cref="KeyManagementService.ImportUilmFileWithResultAsync"/>), each with wall time, allocated bytes and
    /// database commands by name, as the median of 3 runs; plus the process peak working set. Run one workload per
    /// process, in Release:
    /// <c>BLOCKS_UILM_IMPORT_PERF=1 dotnet test server/tests/Localization.DomainService.Tests -c Release --filter "Category=UilmImportPerf&amp;DisplayName~J10b"</c>.
    /// It uses only APIs that also exist before #304, so the same file measures the baseline on the earlier code.
    /// Workload names: format (J, C, X), languages (5, 10), variant (a: first import into an empty project, all new;
    /// b: re-import of the stored keys with 50 changed; c: two concurrent b imports on two projects).
    /// </summary>
    [Trait("Category", "UilmImportPerf")]
    public sealed class UilmImportBenchmarkTests : IDisposable
    {
        private const int Runs = 3;
        private const int KeyCount = UilmImportLimits.MaxKeyRows;
        private const int ModuleCount = 20;
        private const int ChangedKeys = 50;
        private const string User = "perf-user";
        private static readonly string[] _steps = { "analysis", "apply", "worker" };

        private readonly ITestOutputHelper _output;
        private readonly MongoClient _client;
        private readonly string _runTag = Guid.NewGuid().ToString("N")[..10];
        private readonly ConcurrentDictionary<string, IMongoDatabase> _tenants = new();
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, int>> _commands = new();
        private readonly ConcurrentDictionary<string, byte[]> _files = new();
        private readonly Mock<IDbContextProvider> _provider = new();
        private int _databases;

        public UilmImportBenchmarkTests(ITestOutputHelper output)
        {
            _output = output;
            var settings = MongoClientSettings.FromConnectionString(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<MongoDB.Driver.Core.Events.CommandStartedEvent>(e =>
            {
                if (e.DatabaseNamespace?.DatabaseName is { } name && _commands.TryGetValue(name, out var counts))
                {
                    counts.AddOrUpdate(e.CommandName, 1, (_, n) => n + 1);
                }
            });
            _client = new MongoClient(settings);
            _provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns((string tenant) => _tenants[tenant]);
        }

        public void Dispose()
        {
            BlocksContext.ClearContext();
            foreach (var database in _tenants.Values)
            {
                _client.DropDatabase(database.DatabaseNamespace.DatabaseName);
            }
            _client.Dispose();
        }

        /// <summary>One step's measurement.</summary>
        private sealed record StepMeasure(double Milliseconds, long AllocatedBytes, IReadOnlyDictionary<string, int> Commands);

        private static string[] Cultures(int languages) =>
            new[] { "en-US" }.Concat(Enumerable.Range(1, languages - 1).Select(i => "c" + i.ToString(CultureInfo.InvariantCulture))).ToArray();

        private static string ModuleId(int module) => "perf-mod-" + module.ToString("D2", CultureInfo.InvariantCulture);

        /// <summary>Short values, so 20,000 keys in 10 languages stay under the 10 MB file limit in every format.</summary>
        private static Dictionary<string, string?> Values(string[] cultures, int key, string suffix) =>
            cultures.ToDictionary(c => c, c => (string?)$"{key:D5}{suffix}");

        private static List<FixtureRow> Rows(string[] cultures, bool existing) => Enumerable.Range(0, KeyCount).Select(k =>
            new FixtureRow(existing ? ModuleId(k % ModuleCount) : null, "perf-module-" + (k % ModuleCount), "key." + k.ToString("D5", CultureInfo.InvariantCulture),
                Values(cultures, k, existing && k < ChangedKeys ? "b" : "a"))).ToList();

        private static byte[] FileBytes(string format, List<FixtureRow> rows, string[] cultures) => format switch
        {
            "json" => UilmImportFixtures.Json(rows),
            "csv" => UilmImportFixtures.CsvFile(rows, cultures),
            _ => UilmImportFixtures.Xlsx(rows, cultures),
        };

        private string NewTenant()
        {
            var tenant = "perf_" + Guid.NewGuid().ToString("N")[..12];
            var name = $"uilm_perf_{_runTag}_{Interlocked.Increment(ref _databases)}";
            _tenants[tenant] = _client.GetDatabase(name);
            _commands[name] = new ConcurrentDictionary<string, int>();
            return tenant;
        }

        private async Task SeedAsync(string tenant, string[] cultures)
        {
            var database = _tenants[tenant];
            await database.GetCollection<BlocksLanguageModule>("BlocksLanguageModules").InsertManyAsync(
                Enumerable.Range(0, ModuleCount).Select(m => new BlocksLanguageModule { ItemId = ModuleId(m), ModuleName = "perf-module-" + m }));
            var keys = Enumerable.Range(0, KeyCount).Select(k =>
                UilmImportFixtures.StoredKey(ModuleId(k % ModuleCount), "key." + k.ToString("D5", CultureInfo.InvariantCulture), Values(cultures, k, "a")));
            foreach (var chunk in keys.Chunk(5_000))
            {
                await database.GetCollection<BlocksLanguageKey>("BlocksLanguageKeys").InsertManyAsync(chunk, new InsertManyOptions { IsOrdered = false });
            }
        }

        private sealed class FileHandler : HttpMessageHandler
        {
            private readonly ConcurrentDictionary<string, byte[]> _files;
            public FileHandler(ConcurrentDictionary<string, byte[]> files) => _files = files;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_files[request.RequestUri!.AbsolutePath.TrimStart('/')]) });
        }

        /// <summary>Runs analysis, apply re-check and worker for one project and file; returns the three measures.</summary>
        private async Task<Dictionary<string, StepMeasure>> ImportAsync(string tenant, string format, byte[] bytes, int expectedCreated, int expectedUpdated)
        {
            TestBlocksContext.Set(tenant, User);
            var fileId = "file-" + tenant;
            var fileName = "keys." + format;
            _files[fileId] = bytes;
            var storage = new Mock<IStorageDriverService>();
            storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync((GetFileRequest r) => new FileResponse { ItemId = r.FileId, Name = fileName, Url = "https://storage.test/" + r.FileId, SizeInBytes = bytes.LongLength });
            var http = new Mock<IHttpClientFactory>();
            http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new FileHandler(_files)));
            var serviceProvider = new Mock<IServiceProvider>();
            serviceProvider.Setup(p => p.GetService(typeof(IHttpClientFactory))).Returns(http.Object);
            var languages = new Mock<ILanguageManagementService>();
            var cultures = _cultures;
            languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(() => cultures.Select(c => new Language { LanguageCode = c, LanguageName = c }).ToList());
            var keyRepository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);
            var timelineRepository = new KeyTimelineRepository(_provider.Object, new ConfigurationBuilder().Build(), NullLogger<KeyTimelineRepository>.Instance);
            var keyService = new KeyManagementService(keyRepository, timelineRepository, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object, NullLogger<KeyManagementService>.Instance, languages.Object,
                new Mock<IModuleManagementService>().Object, new Mock<IMessageClient>().Object, new Mock<IAssistantService>().Object,
                storage.Object, new StorageHelper(NullLogger<StorageHelper>.Instance, storage.Object), serviceProvider.Object,
                new Mock<INotificationService>().Object, new Mock<IGlossaryRepository>().Object);
            var queue = new Mock<IKeyManagementService>();
            UilmImportRequest? queued = null;
            queue.Setup(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>())).Callback<UilmImportRequest>(r => queued = r).Returns(Task.CompletedTask);
            var review = new UilmImportReviewService(keyRepository, languages.Object, new UilmImportReviewRepository(_provider.Object), storage.Object, http.Object,
                queue.Object, NullLogger<UilmImportReviewService>.Instance);
            var database = _tenants[tenant].DatabaseNamespace.DatabaseName;
            var measures = new Dictionary<string, StepMeasure>();

            async Task<T> Measure<T>(string step, Func<Task<T>> action)
            {
                _commands[database].Clear();
                var allocated = GC.GetTotalAllocatedBytes(true);
                var stopwatch = Stopwatch.StartNew();
                var result = await action().ConfigureAwait(false);
                stopwatch.Stop();
                measures[step] = new StepMeasure(stopwatch.Elapsed.TotalMilliseconds, GC.GetTotalAllocatedBytes(true) - allocated, new Dictionary<string, int>(_commands[database]));
                return result;
            }

            var preview = await Measure("analysis", () => review.PreviewAsync(new UilmImportPreviewRequest { FileId = fileId }));
            preview.StatusCode.Should().Be(200);
            var reviewed = preview.Response;
            var apply = await Measure("apply", () => review.ApplyAsync(new UilmImportRequest
            {
                FileId = fileId, MessageCoRelationId = "perf", ReviewId = reviewed.ReviewId, ContentHash = reviewed.ContentHash, ReviewFingerprint = reviewed.ReviewFingerprint,
            }));
            apply.StatusCode.Should().Be(200);
            queued.Should().NotBeNull();
            var result = await Measure("worker", () => keyService.ImportUilmFileWithResultAsync(new UilmImportEvent
            {
                FileId = fileId, ProjectKey = tenant, MessageCoRelationId = "perf", ReviewId = queued!.ReviewId, ContentHash = queued.ContentHash,
            }));
            result.ErrorCode.Should().BeNull();
            result.Created.Should().Be(expectedCreated);
            result.Updated.Should().Be(expectedUpdated);
            return measures;
        }

        private string[] _cultures = Array.Empty<string>();

        [UilmImportPerfTheory]
        [InlineData("J5a", "json", 5, false)]
        [InlineData("J5b", "json", 5, true)]
        [InlineData("J10a", "json", 10, false)]
        [InlineData("J10b", "json", 10, true)]
        [InlineData("C5a", "csv", 5, false)]
        [InlineData("C5b", "csv", 5, true)]
        [InlineData("C10a", "csv", 10, false)]
        [InlineData("C10b", "csv", 10, true)]
        [InlineData("X5a", "xlsx", 5, false)]
        [InlineData("X5b", "xlsx", 5, true)]
        [InlineData("X10a", "xlsx", 10, false)]
        [InlineData("X10b", "xlsx", 10, true)]
        public async Task Workload(string workload, string format, int languageCount, bool reimport)
        {
            _cultures = Cultures(languageCount);
            var bytes = FileBytes(format, Rows(_cultures, reimport), _cultures);
            var runs = new List<Dictionary<string, StepMeasure>>();
            for (var run = 0; run < Runs; run++)
            {
                var tenant = NewTenant();
                if (reimport)
                {
                    await SeedAsync(tenant, _cultures);
                }
                var measures = await ImportAsync(tenant, format, bytes, reimport ? 0 : KeyCount, reimport ? ChangedKeys : 0);
                var written = reimport
                    ? await _tenants[tenant].GetCollection<BlocksLanguageKey>("BlocksLanguageKeys").CountDocumentsAsync(k => k.LastUpdateDate != new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc))
                    : await _tenants[tenant].GetCollection<BlocksLanguageKey>("BlocksLanguageKeys").CountDocumentsAsync(FilterDefinition<BlocksLanguageKey>.Empty);
                var timelineRows = await _tenants[tenant].GetCollection<KeyTimeline>("KeyTimelines").CountDocumentsAsync(FilterDefinition<KeyTimeline>.Empty);
                _output.WriteLine($"{workload} run {run + 1}: {Describe(measures)}; keys written {written}, timeline rows {timelineRows}");
                runs.Add(measures);
                await _client.DropDatabaseAsync(_tenants[tenant].DatabaseNamespace.DatabaseName);
                _tenants.TryRemove(tenant, out _);
                BlocksContext.ClearContext();
            }

            Report(workload, $"{bytes.Length / 1024} KB file", runs);
        }

        [UilmImportPerfTheory]
        [InlineData("J10c")]
        public async Task Concurrent(string workload)
        {
            _cultures = Cultures(10);
            var bytes = FileBytes("json", Rows(_cultures, existing: true), _cultures);
            var walls = new List<double>();
            var runs = new List<Dictionary<string, StepMeasure>>();
            for (var run = 0; run < Runs; run++)
            {
                var tenants = new[] { NewTenant(), NewTenant() };
                foreach (var tenant in tenants)
                {
                    await SeedAsync(tenant, _cultures);
                }

                var stopwatch = Stopwatch.StartNew();
                var results = await Task.WhenAll(tenants.Select(t => Task.Run(() => ImportAsync(t, "json", bytes, 0, ChangedKeys))));
                stopwatch.Stop();
                walls.Add(stopwatch.Elapsed.TotalMilliseconds);
                _output.WriteLine($"{workload} run {run + 1}: both imports {stopwatch.Elapsed.TotalMilliseconds:F0} ms; first {Describe(results[0])}; second {Describe(results[1])}");
                runs.AddRange(results);
                foreach (var tenant in tenants)
                {
                    await _client.DropDatabaseAsync(_tenants[tenant].DatabaseNamespace.DatabaseName);
                    _tenants.TryRemove(tenant, out _);
                }
            }

            Report(workload, $"both imports median {Median(walls):F0} ms", runs);
        }

        private static double Median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return sorted[sorted.Count / 2];
        }

        private static string Commands(IReadOnlyDictionary<string, int> commands) =>
            string.Join(" ", commands.Where(c => c.Key is not ("hello" or "isMaster" or "endSessions" or "ping")).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}={c.Value}"));

        private static string Describe(Dictionary<string, StepMeasure> measures) =>
            string.Join("; ", _steps.Select(s => $"{s} {measures[s].Milliseconds:F0} ms, {measures[s].AllocatedBytes / (1024 * 1024)} MB alloc, [{Commands(measures[s].Commands)}]"));

        /// <summary>The median of each metric per step, with the process peak working set.</summary>
        private void Report(string workload, string note, List<Dictionary<string, StepMeasure>> runs)
        {
            var peak = Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024);
            _output.WriteLine($"{workload} RESULT ({note}; median of {runs.Count}; peak working set {peak} MB)");
            _output.WriteLine("| step | ms | alloc MB | db commands |");
            _output.WriteLine("|---|---|---|---|");
            foreach (var step in _steps)
            {
                var names = runs.SelectMany(r => r[step].Commands.Keys).Distinct(StringComparer.Ordinal);
                var commands = names.ToDictionary(n => n, n => (int)Median(runs.Select(r => (double)r[step].Commands.GetValueOrDefault(n))), StringComparer.Ordinal);
                _output.WriteLine($"| {step} | {Median(runs.Select(r => r[step].Milliseconds)):F0} | {Median(runs.Select(r => (double)r[step].AllocatedBytes)) / (1024 * 1024):F0} | {Commands(commands)} |");
            }
        }
    }
}
