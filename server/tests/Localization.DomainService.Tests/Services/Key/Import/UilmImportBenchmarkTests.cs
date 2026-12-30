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
    /// #305 (story #298 rule 7, D16; spec §5) benchmark of the background review and the import: for each workload, two
    /// imports at once (two projects), each measured per step: the <b>preview</b> call (replacing the caller's earlier
    /// ready review of the same size), the <b>analysis</b> (the consumer's service, start to ready), the <b>status</b> call
    /// on the ready review, the <b>apply</b> call (checked without the file) and the <b>worker</b> write (the applied
    /// review's rows), with wall time, allocated bytes and database commands by name; median of 3 runs of the slower of
    /// the two imports, plus the process peak working set. Files are generated once by the <c>UilmImportPerfFiles</c>
    /// category into <c>BLOCKS_UILM_IMPORT_PERF_DIR</c>, so generating them never counts in the peak. One workload per
    /// process, in Release:
    /// <c>BLOCKS_UILM_IMPORT_PERF=1 BLOCKS_UILM_IMPORT_PERF_DIR=/path dotnet test server/tests/Localization.DomainService.Tests -c Release --filter "Category=UilmImportPerf&amp;DisplayName~J10b-100k;"</c>.
    /// Workload names: format (J, C, X), languages (5, 10), variant (a: first import into an empty project, all new;
    /// b: re-import of the stored keys with 50 changed), size; <c>N-J</c>, <c>N-C</c>, <c>N-X</c>: 100,000 keys in 10
    /// languages with long, varied values, the file just under 50 MB (A13b); <c>M-J</c>, <c>M-C</c>, <c>M-X</c>: the same
    /// with 50,000 keys, measuring the byte cap at the next key count down (A13c). The workloads run against the candidate
    /// limits (100,000 keys, 50 MB); once the measured limits are lower, the larger workloads are refused, as intended.
    /// XLF (#416 §5): <c>L-20k</c> and <c>L-50k</c> (a first import of a translation file, <c>en-US</c> source and a
    /// <c>c1</c> target, into one module), <c>L-M</c> (50,000 units with long values, the file just under 49 MB),
    /// <c>L-I-20k</c> (inline elements in 10% of the units) and <c>L-R-20k</c> (re-importing the unchanged file: the apply
    /// answers NOTHING_TO_IMPORT and there is no worker step).
    /// </summary>
    public sealed class UilmImportBenchmarkTests : IDisposable
    {
        private const int Runs = 3;
        private const int ModuleCount = 20;
        private const int ChangedKeys = 50;
        private const string User = "perf-user";
        private const long NearLimitTarget = 49L * 1024 * 1024 + 512 * 1024;
        /// <summary>XLF near-limit files stay under today's 49 MB cap (#416 §5).</summary>
        private const long XlfNearLimitTarget = 48L * 1024 * 1024 + 768 * 1024;
        /// <summary>The candidate file cap the near-limit files are generated under (D16 cap: 50 MB).</summary>
        private const long CandidateMaxFileBytes = 50L * 1024 * 1024;
        private static readonly string[] _steps = { "preview", "analysis", "status", "apply", "worker" };
        private static readonly int[] _sizes = { 20_000, 50_000, 100_000 };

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

        /// <summary>A workload: its name, format, languages, re-import or not, key count and whether its values are long (near 50 MB).</summary>
        public sealed record PerfWorkload(string Name, string Format, int Languages, bool Reimport, int Keys, bool NearLimit, bool Inline = false)
        {
            public override string ToString() => Name + ";";
        }

        public static TheoryData<string> Workloads()
        {
            var data = new TheoryData<string>();
            foreach (var workload in All())
            {
                data.Add(workload.Name + ";");
            }
            return data;
        }

        private static IEnumerable<PerfWorkload> All()
        {
            foreach (var size in _sizes)
            {
                foreach (var (letter, format) in new[] { ("J", "json"), ("C", "csv"), ("X", "xlsx") })
                {
                    foreach (var languages in new[] { 5, 10 })
                    {
                        foreach (var reimport in new[] { false, true })
                        {
                            yield return new PerfWorkload($"{letter}{languages}{(reimport ? "b" : "a")}-{size / 1000}k", format, languages, reimport, size, false);
                        }
                    }
                }
            }
            foreach (var (letter, format) in new[] { ("J", "json"), ("C", "csv"), ("X", "xlsx") })
            {
                yield return new PerfWorkload("N-" + letter, format, 10, false, 100_000, true);
            }
            foreach (var (letter, format) in new[] { ("J", "json"), ("C", "csv"), ("X", "xlsx") })
            {
                yield return new PerfWorkload("M-" + letter, format, 10, false, 50_000, true);
            }
            yield return new PerfWorkload("L-20k", "xlf", 2, false, 20_000, false);
            yield return new PerfWorkload("L-50k", "xlf", 2, false, 50_000, false);
            yield return new PerfWorkload("L-M", "xlf", 2, false, 50_000, true);
            yield return new PerfWorkload("L-I-20k", "xlf", 2, false, 20_000, false, Inline: true);
            yield return new PerfWorkload("L-R-20k", "xlf", 2, true, 20_000, false);
        }

        /// <summary>The module of every XLF unit; the review's chosen module.</summary>
        private static readonly string _xlfModule = ModuleId(0);

        /// <summary>An XLF row's value: the plain one, with an interpolation in every tenth unit of an inline workload.</summary>
        private static string XlfValue(PerfWorkload workload, int key, string value) =>
            workload.Inline && key % 10 == 0 ? value + " <x id=\"INTERPOLATION\"/>" : value;

        /// <summary>An XLF workload's rows: never changed values (its re-import is the unchanged file).</summary>
        private static List<FixtureRow> XlfRows(PerfWorkload workload, string[] cultures) => Rows(workload with { Reimport = false }, cultures);

        /// <summary>A translation file: one unit per key, the en-US value as source and the c1 value as target.</summary>
        private static byte[] XlfBytes(PerfWorkload workload, List<FixtureRow> rows)
        {
            var text = new System.Text.StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">");
            text.Append("<file source-language=\"en-US\" target-language=\"c1\" datatype=\"plaintext\" original=\"ng2.template\"><body>");
            for (var k = 0; k < rows.Count; k++)
            {
                var row = rows[k];
                text.Append("<trans-unit id=\"").Append(row.KeyName).Append("\"><source>")
                    .Append(XlfValue(workload, k, System.Security.SecurityElement.Escape(row.Values["en-US"]) ?? string.Empty))
                    .Append("</source><target state=\"translated\">")
                    .Append(XlfValue(workload, k, System.Security.SecurityElement.Escape(row.Values["c1"]) ?? string.Empty))
                    .Append("</target></trans-unit>");
            }
            text.Append("</body></file></xliff>");
            return System.Text.Encoding.UTF8.GetBytes(text.ToString());
        }

        private static PerfWorkload Find(string name) => All().Single(w => w.Name + ";" == name);

        private static string[] Cultures(int languages) =>
            new[] { "en-US" }.Concat(Enumerable.Range(1, languages - 1).Select(i => "c" + i.ToString(CultureInfo.InvariantCulture))).ToArray();

        private static string ModuleId(int module) => "perf-mod-" + module.ToString("D2", CultureInfo.InvariantCulture);

        private static string KeyName(int key) => "key." + key.ToString("D6", CultureInfo.InvariantCulture);

        private static Dictionary<string, string?> Values(string[] cultures, int key, string suffix) =>
            cultures.ToDictionary(c => c, c => (string?)$"{key:D6}{suffix}");

        private static readonly string[] _words =
        {
            "account", "button", "cancel", "delete", "export", "filter", "global", "history", "import", "journal", "keyboard", "language",
            "message", "network", "option", "preview", "question", "review", "settings", "timeline", "update", "value", "window", "zone",
        };

        /// <summary>Long, varied text of about <paramref name="length"/> characters (seeded, so every run reads the same file).</summary>
        private static string LongValue(Random random, int length)
        {
            var text = new System.Text.StringBuilder(length + 16);
            while (text.Length < length)
            {
                text.Append(_words[random.Next(_words.Length)]).Append(' ').Append(random.Next(100_000).ToString(CultureInfo.InvariantCulture)).Append(' ');
            }
            return text.ToString(0, length);
        }

        private static List<FixtureRow> Rows(PerfWorkload workload, string[] cultures, int valueLength = 0)
        {
            var random = new Random(305);
            return Enumerable.Range(0, workload.Keys).Select(k =>
                new FixtureRow(workload.Reimport ? ModuleId(k % ModuleCount) : null, "perf-module-" + (k % ModuleCount), KeyName(k),
                    workload.NearLimit
                        ? cultures.ToDictionary(c => c, _ => (string?)LongValue(random, valueLength))
                        : Values(cultures, k, workload.Reimport && k < ChangedKeys ? "b" : "a"))).ToList();
        }

        private static byte[] FileBytes(PerfWorkload workload, List<FixtureRow> rows, string[] cultures) => workload.Format switch
        {
            "json" => UilmImportFixtures.Json(rows),
            "csv" => UilmImportFixtures.CsvFile(rows, cultures),
            "xlf" => XlfBytes(workload, rows),
            _ => UilmImportFixtures.Xlsx(rows, cultures),
        };

        private static string FileDirectory() =>
            Environment.GetEnvironmentVariable("BLOCKS_UILM_IMPORT_PERF_DIR") is { Length: > 0 } dir ? dir : Path.Combine(Path.GetTempPath(), "uilm-import-perf");

        private static string FilePath(PerfWorkload workload) => Path.Combine(FileDirectory(), workload.Name + "." + workload.Format);

        /// <summary>
        /// The workload's file. A near-limit file's value length is fitted from two small samples (size is linear in it)
        /// so the whole file lands just under 50 MB, and checked: it must be under the limit and above 45 MB.
        /// </summary>
        private static byte[] Generate(PerfWorkload workload)
        {
            var cultures = Cultures(workload.Languages);
            if (!workload.NearLimit)
            {
                return FileBytes(workload, workload.Format == "xlf" ? XlfRows(workload, cultures) : Rows(workload, cultures), cultures);
            }

            var sample = workload with { Keys = 2_000 };
            var target = workload.Format == "xlf" ? XlfNearLimitTarget : NearLimitTarget;
            long SampleSize(int length) => FileBytes(workload, Rows(sample, cultures, length), cultures).LongLength;
            var small = SampleSize(10);
            var large = SampleSize(60);
            var perChar = (large - small) / 50.0 * workload.Keys / sample.Keys;
            var fixedPart = small * (double)workload.Keys / sample.Keys - perChar * 10;
            var length = (int)Math.Floor((target - fixedPart) / perChar);
            // XLSX compresses better at full size than the sample predicts: refit from the whole file until it lands.
            for (var attempt = 0; ; attempt++)
            {
                var bytes = FileBytes(workload, Rows(workload, cultures, length), cultures);
                var near = bytes.LongLength > 45L * 1024 * 1024;
                var cap = workload.Format == "xlf" ? UilmImportLimits.MaxFileBytes + 1 : CandidateMaxFileBytes;
                if ((bytes.LongLength < cap && near) || attempt == 12)
                {
                    bytes.LongLength.Should().BeInRange(45L * 1024 * 1024 + 1, cap - 1, "the near-limit workload must be just under the limit");
                    return bytes;
                }
                length = bytes.LongLength >= cap
                    ? (int)(length * 0.995)
                    : (int)(length * (double)target / bytes.LongLength);
            }
        }

        [UilmImportPerfTheory]
        [Trait("Category", "UilmImportPerfFiles")]
        [MemberData(nameof(Workloads))]
        public async Task Prepare(string workload)
        {
            var w = Find(workload);
            var path = FilePath(w);
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(FileDirectory());
                var bytes = Generate(w);
                await File.WriteAllBytesAsync(path + ".tmp", bytes);
                File.Move(path + ".tmp", path, overwrite: true);
            }
            _output.WriteLine($"{w.Name}: {new FileInfo(path).Length} bytes at {path}");
        }

        private string NewTenant()
        {
            var tenant = "perf_" + Guid.NewGuid().ToString("N")[..12];
            var name = $"uilm_perf_{_runTag}_{Interlocked.Increment(ref _databases)}";
            _tenants[tenant] = _client.GetDatabase(name);
            _commands[name] = new ConcurrentDictionary<string, int>();
            return tenant;
        }

        private async Task SeedAsync(string tenant, PerfWorkload workload, string[] cultures)
        {
            var database = _tenants[tenant];
            await database.GetCollection<BlocksLanguageModule>("BlocksLanguageModules").InsertManyAsync(
                Enumerable.Range(0, ModuleCount).Select(m => new BlocksLanguageModule { ItemId = ModuleId(m), ModuleName = "perf-module-" + m }));
            // A project's key indexes exist once its Keys page has been opened (Key/Gets starts them), as before any import.
            (await KeyIndexInitializer.EnsureAsync(tenant, database.GetCollection<KeyModel>("BlocksLanguageKeys"), NullLogger.Instance)).Should().BeTrue();
            if (!workload.Reimport)
            {
                return;
            }
            var keys = workload.Format == "xlf"
                ? Enumerable.Range(0, workload.Keys).Select(k => UilmImportFixtures.StoredKey(_xlfModule, KeyName(k), Values(cultures, k, "a")))
                : Enumerable.Range(0, workload.Keys).Select(k => UilmImportFixtures.StoredKey(ModuleId(k % ModuleCount), KeyName(k), Values(cultures, k, "a")));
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

        /// <summary>Runs preview, analysis, status, apply and worker for one project and file; returns the five measures.</summary>
        private async Task<Dictionary<string, StepMeasure>> ImportAsync(string tenant, PerfWorkload workload, byte[] bytes, string[] cultures)
        {
            TestBlocksContext.Set(tenant, User);
            var fileId = "file-" + tenant;
            var fileName = "keys." + workload.Format;
            _files[fileId] = bytes;
            var storage = new Mock<IStorageDriverService>();
            storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync((GetFileRequest r) => new FileResponse { ItemId = r.FileId, Name = fileName, Url = "https://storage.test/" + r.FileId, SizeInBytes = bytes.LongLength });
            var http = new Mock<IHttpClientFactory>();
            http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new FileHandler(_files)));
            var reviewRepository = new UilmImportReviewRepository(_provider.Object);
            var serviceProvider = new Mock<IServiceProvider>();
            serviceProvider.Setup(p => p.GetService(typeof(IHttpClientFactory))).Returns(http.Object);
            serviceProvider.Setup(p => p.GetService(typeof(IUilmImportReviewRepository))).Returns(reviewRepository);
            var languages = new Mock<ILanguageManagementService>();
            languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(() => cultures.Select(c => new Language { LanguageCode = c, LanguageName = c, IsDefault = c == "en-US" }).ToList());
            var keyRepository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);
            var timelineRepository = new KeyTimelineRepository(_provider.Object, new ConfigurationBuilder().Build(), NullLogger<KeyTimelineRepository>.Instance);
            var keyService = new KeyManagementService(keyRepository, timelineRepository, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object, NullLogger<KeyManagementService>.Instance, languages.Object,
                new Mock<IModuleManagementService>().Object, new Mock<IMessageClient>().Object, new Mock<IAssistantService>().Object,
                storage.Object, new StorageHelper(NullLogger<StorageHelper>.Instance, storage.Object), serviceProvider.Object,
                new Mock<INotificationService>().Object, new Mock<IGlossaryRepository>().Object);
            var queue = new Mock<IKeyManagementService>();
            UilmImportRequest? queued = null;
            UilmImportAnalysisEvent? analysisEvent = null;
            queue.Setup(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>())).Callback<UilmImportRequest>(r => queued = r).Returns(Task.CompletedTask);
            queue.Setup(k => k.SendUilmImportAnalysisEvent(It.IsAny<UilmImportAnalysisEvent>())).Callback<UilmImportAnalysisEvent>(e => analysisEvent = e).Returns(Task.CompletedTask);
            var notifications = new Mock<INotificationService>();
            notifications.Setup(n => n.NotifyImportReviewEvent(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string?>())).ReturnsAsync(true);
            var review = new UilmImportReviewService(keyRepository, languages.Object, reviewRepository, new UilmImportFileAccess(storage.Object, http.Object),
                queue.Object, NullLogger<UilmImportReviewService>.Instance);
            var analysis = new UilmImportAnalysisService(reviewRepository, keyRepository, languages.Object, new UilmImportFileAccess(storage.Object, http.Object),
                notifications.Object, NullLogger<UilmImportAnalysisService>.Instance);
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

            // The caller's earlier ready review of the same size: the preview's heaviest case deletes it and its rows.
            var isXlf = workload.Format == "xlf";
            UilmImportPreviewRequest PreviewRequest() => isXlf
                ? new UilmImportPreviewRequest { FileId = fileId, XlfLanguage = "c1", XlfModuleId = _xlfModule }
                : new UilmImportPreviewRequest { FileId = fileId };
            (await review.PreviewAsync(PreviewRequest())).StatusCode.Should().Be(200);
            await analysis.AnalyseAsync(analysisEvent!);

            var preview = await Measure("preview", () => review.PreviewAsync(PreviewRequest()));
            preview.StatusCode.Should().Be(200);
            preview.Response.Status.Should().Be(UilmImportReviewStatus.Analysing);
            await Measure("analysis", async () => { await analysis.AnalyseAsync(analysisEvent!); return true; });
            var status = await Measure("status", () => review.GetReviewAsync(new UilmImportReviewIdRequest { ReviewId = preview.Response.ReviewId }));
            status.StatusCode.Should().Be(200);
            var reviewed = status.Response;
            reviewed.Status.Should().Be(UilmImportReviewStatus.Ready, reviewed.ErrorCode);
            var apply = await Measure("apply", () => review.ApplyAsync(new UilmImportRequest
            {
                FileId = fileId, MessageCoRelationId = "perf", ReviewId = reviewed.ReviewId, ContentHash = reviewed.ContentHash, ReviewFingerprint = reviewed.ReviewFingerprint,
            }));
            if (isXlf && workload.Reimport)
            {
                // The unchanged file: the apply check answers NOTHING_TO_IMPORT and the worker has nothing to do.
                apply.Response.Errors.Should().ContainValue(UilmImportErrorCodes.NothingToImport);
                measures["worker"] = new StepMeasure(0, 0, new Dictionary<string, int>());
                return measures;
            }
            apply.StatusCode.Should().Be(200);
            queued.Should().NotBeNull();
            var result = await Measure("worker", () => keyService.ImportUilmFileWithResultAsync(new UilmImportEvent
            {
                FileId = fileId, ProjectKey = tenant, MessageCoRelationId = "perf", ReviewId = queued!.ReviewId, ContentHash = queued.ContentHash,
            }));
            result.ErrorCode.Should().BeNull();
            result.Created.Should().Be(workload.Reimport ? 0 : workload.Keys, result.ErrorCode);
            result.Updated.Should().Be(workload.Reimport ? ChangedKeys : 0);
            return measures;
        }

        [UilmImportPerfTheory]
        [Trait("Category", "UilmImportPerf")]
        [MemberData(nameof(Workloads))]
        public async Task Workload(string workload)
        {
            var w = Find(workload);
            var path = FilePath(w);
            File.Exists(path).Should().BeTrue($"run the UilmImportPerfFiles category first to generate {path}");
            var bytes = await File.ReadAllBytesAsync(path);
            var cultures = Cultures(w.Languages);
            var runs = new List<Dictionary<string, StepMeasure>>();
            for (var run = 0; run < Runs; run++)
            {
                var tenants = new[] { NewTenant(), NewTenant() };
                foreach (var tenant in tenants)
                {
                    await SeedAsync(tenant, w, cultures);
                }

                var stopwatch = Stopwatch.StartNew();
                var results = await Task.WhenAll(tenants.Select(t => Task.Run(() => ImportAsync(t, w, bytes, cultures))));
                stopwatch.Stop();
                // The slower of the two imports at each step.
                var slower = _steps.ToDictionary(s => s, s => results.OrderByDescending(r => r[s].Milliseconds).First()[s]);
                _output.WriteLine($"{w.Name} run {run + 1}: both {stopwatch.Elapsed.TotalMilliseconds:F0} ms; first {Describe(results[0])}; second {Describe(results[1])}");
                runs.Add(slower);
                foreach (var tenant in tenants)
                {
                    await _client.DropDatabaseAsync(_tenants[tenant].DatabaseNamespace.DatabaseName);
                    _tenants.TryRemove(tenant, out _);
                }
                BlocksContext.ClearContext();
            }

            Report(w, bytes.LongLength, runs);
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

        /// <summary>The median of each metric per step, the process peak working set and the D16 verdict; one BENCH line for the PR table.</summary>
        private void Report(PerfWorkload workload, long fileBytes, List<Dictionary<string, StepMeasure>> runs)
        {
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            var peak = process.PeakWorkingSet64 / (1024 * 1024);
            var ms = _steps.ToDictionary(s => s, s => Median(runs.Select(r => r[s].Milliseconds)));
            var pass = ms["preview"] <= 2_000 && ms["status"] <= 1_000 && ms["apply"] <= 10_000
                       && ms["analysis"] <= 600_000 && ms["worker"] <= 600_000 && peak <= 2_048;
            _output.WriteLine($"{workload.Name} RESULT ({fileBytes} bytes; 2 at once; median of {runs.Count} of the slower import; peak working set {peak} MB; D16 {(pass ? "PASS" : "FAIL")})");
            _output.WriteLine("| step | ms | alloc MB | db commands |");
            _output.WriteLine("|---|---|---|---|");
            foreach (var step in _steps)
            {
                var names = runs.SelectMany(r => r[step].Commands.Keys).Distinct(StringComparer.Ordinal);
                var commands = names.ToDictionary(n => n, n => (int)Median(runs.Select(r => (double)r[step].Commands.GetValueOrDefault(n))), StringComparer.Ordinal);
                _output.WriteLine($"| {step} | {ms[step]:F0} | {Median(runs.Select(r => (double)r[step].AllocatedBytes)) / (1024 * 1024):F0} | {Commands(commands)} |");
            }
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"BENCH|{workload.Name}|{workload.Keys}|{workload.Languages}|{workload.Format}|{fileBytes}|{ms["preview"]:F0}|{ms["status"]:F0}|{ms["analysis"]:F0}|{ms["apply"]:F0}|{ms["worker"]:F0}|{peak}|{(pass ? "PASS" : "FAIL")}"));
        }
    }
}
