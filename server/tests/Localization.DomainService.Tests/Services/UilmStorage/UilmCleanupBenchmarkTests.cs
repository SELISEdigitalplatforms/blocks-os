using System.Diagnostics;
using System.Globalization;
using Blocks.Genesis;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.UilmStorage;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;
using StorageDriver;
using Xunit;
using Xunit.Abstractions;
using KeyModel = Localization.DomainService.Services.Key;
using KeyTimeline = Localization.DomainService.Services.KeyTimeline;
using ModuleModel = Localization.DomainService.Services.Module;

namespace Localization.DomainService.Tests.Services.UilmStorage
{
    /// <summary>Runs only when BLOCKS_UILM_CLEANUP_PERF=1: the fixture holds 200,000 keys and a publish takes seconds.</summary>
    public sealed class UilmCleanupPerfFactAttribute : FactAttribute
    {
        public UilmCleanupPerfFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("BLOCKS_UILM_CLEANUP_PERF") != "1")
            {
                Skip = "Set BLOCKS_UILM_CLEANUP_PERF=1 to run the UILM published-file cleanup benchmark.";
            }
        }
    }

    /// <summary>
    /// The workload of the published-file cleanup (section 5 of its spec): one tenant with 200 modules and 20 languages
    /// plus the <c>key</c> file (4,200 pointers with a <c>FileId</c>, all Live in the ledger) and 1,000 keys per module;
    /// variant S adds 50 orphan module names (1,050 pointers).
    /// </summary>
    internal sealed class UilmCleanupFixture
    {
        public const int Modules = 200;
        public const int Languages = 20;
        public const int KeysPerModule = 1_000;
        public const int OrphanModules = 50;

        private readonly IMongoDatabase _database;

        public UilmCleanupFixture(IMongoDatabase database) => _database = database;

        public static IReadOnlyList<string> LanguageCodes { get; } =
            new[] { "en-US", "de-DE" }.Concat(Enumerable.Range(0, Languages - 2).Select(i => $"x{i:D2}-XX")).ToList();

        public static string ModuleName(int index) => $"module-{index:D3}";

        public static string ModuleId(int index) => $"mid-{index:D3}";

        public IMongoCollection<UilmFile> UilmFiles => _database.GetCollection<UilmFile>("UilmFiles");
        public IMongoCollection<UilmStoredFile> StoredFiles => _database.GetCollection<UilmStoredFile>(UilmStoredFileRepository.CollectionName);
        public IMongoCollection<BlocksLanguageModule> ModuleRows => _database.GetCollection<BlocksLanguageModule>("BlocksLanguageModules");
        public IMongoCollection<BlocksLanguage> LanguageRows => _database.GetCollection<BlocksLanguage>("BlocksLanguages");
        public IMongoCollection<BlocksLanguageKey> KeyRows => _database.GetCollection<BlocksLanguageKey>("BlocksLanguageKeys");

        public async Task LoadAsync(string tenantId)
        {
            // Content-only publishing: the publish row then measures the database work and never calls Storage.
            await _database.GetCollection<UilmStorageSettings>(UilmStorageSettingsRepository.CollectionName)
                .InsertOneAsync(new UilmStorageSettings { PublishToStorage = false });

            await LanguageRows.InsertManyAsync(LanguageCodes.Select((code, i) => Language(code, tenantId, i == 0)));
            await ModuleRows.InsertManyAsync(Enumerable.Range(0, Modules).Select(i => Module(ModuleId(i), ModuleName(i), tenantId)));
            for (var m = 0; m < Modules; m++)
            {
                await KeyRows.InsertManyAsync(Keys(ModuleId(m), $"k{m}", KeysPerModule, tenantId));
                await InsertPointersAsync(ModuleName(m), LanguageCodes.Append(UilmFile.KeyLanguage), version: 1);
            }
        }

        public Task InsertOrphansAsync() =>
            Task.WhenAll(Enumerable.Range(0, OrphanModules)
                .Select(i => InsertPointersAsync($"orphan-{i:D2}", LanguageCodes.Append(UilmFile.KeyLanguage), version: 1)));

        public static BlocksLanguage Language(string code, string tenantId, bool isDefault) => new()
        {
            ItemId = "lang-" + code, LanguageCode = code, LanguageName = "Language " + code, IsDefault = isDefault, TenantId = tenantId,
            CreateDate = DateTime.UtcNow, LastUpdateDate = DateTime.UtcNow
        };

        public static BlocksLanguageModule Module(string id, string name, string tenantId) => new()
        {
            ItemId = id, ModuleName = name, Name = name, TenantId = tenantId, CreateDate = DateTime.UtcNow, LastUpdateDate = DateTime.UtcNow
        };

        public static IEnumerable<BlocksLanguageKey> Keys(string moduleId, string prefix, int count, string tenantId) =>
            Enumerable.Range(0, count).Select(k => new BlocksLanguageKey
            {
                ItemId = $"{prefix}-{k}",
                KeyName = $"{prefix}.key.{k}",
                ModuleId = moduleId,
                Value = $"Value {k}",
                TenantId = tenantId,
                Resources = LanguageCodes.Select(c => new Resource { Culture = c, Value = $"{c} text {k}" }).ToArray(),
                Routes = new List<string>(),
                CreateDate = DateTime.UtcNow,
                LastUpdateDate = DateTime.UtcNow
            });

        /// <summary>One pointer per language, each with a Live ledger file, published an hour ago.</summary>
        public async Task InsertPointersAsync(string moduleName, IEnumerable<string> languages, int version)
        {
            var publishedAt = DateTime.UtcNow.AddHours(-1);
            var pointers = languages.Select(language => new UilmFile
            {
                Id = UilmFile.PointerId(moduleName, language),
                ModuleName = moduleName,
                Language = language,
                Content = "{}",
                FileId = $"file-{moduleName}-{language}-{Guid.NewGuid():N}",
                Url = "https://storage.invalid/" + moduleName + "/" + language,
                Version = version,
                PublishedAt = publishedAt
            }).ToList();
            await UilmFiles.DeleteManyAsync(Builders<UilmFile>.Filter.In(f => f.Id, pointers.Select(p => p.Id)));
            await UilmFiles.InsertManyAsync(pointers);
            await StoredFiles.InsertManyAsync(pointers.Select(p => new UilmStoredFile
            {
                Id = p.FileId!, ModuleName = moduleName, Language = p.Language, State = UilmStoredFileState.Live, CreatedAt = publishedAt
            }));
        }
    }

    /// <summary>
    /// Opt-in benchmark of the operations the published-file cleanup touches (spec section 5, C15): module delete
    /// without keys and with 1,000 keys moved, language delete, and a full publish with and without orphans. Each
    /// operation runs after warm-ups and prints a <c>BENCH|operation|runs|p50 ms|p95 ms</c> line. It uses only public
    /// APIs that exist before the change, so the same file measures the baseline (P0) and the branch:
    /// <c>BLOCKS_UILM_CLEANUP_PERF=1 dotnet test server/tests/Localization.DomainService.Tests -c Release --filter "Category=UilmCleanupPerf" --logger "console;verbosity=detailed"</c>.
    /// <c>BLOCKS_UILM_CLEANUP_PERF_RUNS</c> (default 50) and <c>BLOCKS_UILM_CLEANUP_PERF_PUBLISH_RUNS</c> (default 10;
    /// one full publish writes 4,200 files) change the run counts; <c>BLOCKS_UILM_CLEANUP_PERF_PUBLISH_KEYS</c> (default 100)
    /// sets the keys per module for the publish rows.
    /// </summary>
    [Trait("Category", "UilmCleanupPerf")]
    public sealed class UilmCleanupBenchmarkTests : IDisposable
    {
        private const string Tenant = "uilm-cleanup-perf";
        private const int WarmUps = 5;
        private const int PublishWarmUps = 2;

        private readonly ITestOutputHelper _output;
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_uilm_cleanup_perf_" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly UilmCleanupFixture _fixture;
        private readonly ServiceProvider _services;

        public UilmCleanupBenchmarkTests(ITestOutputHelper output)
        {
            _output = output;
            TestBlocksContext.Set(Tenant);
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _provider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database);
            _fixture = new UilmCleanupFixture(_database);
            _services = BuildServices();
        }

        public void Dispose()
        {
            _services.Dispose();
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private static int Runs(string variable, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(variable), NumberStyles.Integer, CultureInfo.InvariantCulture, out var runs) && runs > 0 ? runs : fallback;

        private ServiceProvider BuildServices()
        {
            var services = new ServiceCollection();
            services.AddSingleton(_provider.Object);
            services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
            services.AddSingleton<IKeyRepository, KeyRepository>();
            services.AddSingleton<IModuleRepository, ModuleRepository>();
            services.AddSingleton<ILanguageRepository, LanguageRepository>();
            services.AddSingleton<IUilmStoredFileRepository, UilmStoredFileRepository>();
            services.AddSingleton<IUilmStorageSettingsRepository, UilmStorageSettingsRepository>();
            services.AddSingleton<IUilmPublishCounterRepository, UilmPublishCounterRepository>();
            services.AddSingleton(Mock.Of<ILanguageFileGenerationHistoryRepository>());
            services.AddSingleton(Mock.Of<IStorageDriverService>());
            services.AddSingleton(Mock.Of<IHttpClientFactory>());
            services.AddSingleton(sp => new UilmStorageInfrastructure(new UilmStorageOptions(), sp.GetRequiredService<IHttpClientFactory>(), TimeProvider.System));
            services.AddSingleton<IUilmFilePublisher, UilmFilePublisher>();
            // The cleaner exists only after the change; registering it by name keeps this file valid for the baseline.
            var cleaner = typeof(UilmFilePublisher).Assembly.GetType("Localization.DomainService.Services.UilmStorage.UilmPublishedFileCleaner");
            var cleanerContract = typeof(UilmFilePublisher).Assembly.GetType("Localization.DomainService.Services.UilmStorage.IUilmPublishedFileCleaner");
            if (cleaner != null && cleanerContract != null) services.AddSingleton(cleanerContract, cleaner);
            _output.WriteLine($"BENCH|cleaner|{(cleaner != null ? "present" : "absent (baseline)")}");

            var glossaries = new Mock<IGlossaryRepository>();
            glossaries.Setup(g => g.GetByModuleIdAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(new List<Localization.DomainService.Services.Glossary>());
            services.AddSingleton(glossaries.Object);
            var timelines = new Mock<IKeyTimelineRepository>();
            timelines.Setup(t => t.GetLatestPublishTimelinesAsync(It.IsAny<List<string>>(), It.IsAny<string>()))
                .ReturnsAsync(new Dictionary<string, KeyTimeline>());
            services.AddSingleton(timelines.Object);
            services.AddSingleton(Mock.Of<IValidator<ModuleModel>>());
            services.AddSingleton(Mock.Of<IActionPublisher>());
            return services.BuildServiceProvider();
        }

        private ModuleManagementService ModuleService() => ActivatorUtilities.CreateInstance<ModuleManagementService>(_services);

        private LanguageManagementService LanguageService() =>
            ActivatorUtilities.CreateInstance<LanguageManagementService>(_services, Mock.Of<IValidator<Language>>());

        private KeyManagementService KeyService(ModuleManagementService modules)
        {
            var languages = new Mock<ILanguageManagementService>();
            languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(UilmCleanupFixture.LanguageCodes
                .Select((c, i) => new Language { ItemId = "lang-" + c, LanguageCode = c, LanguageName = c, IsDefault = i == 0 }).ToList());
            var storage = Mock.Of<IStorageDriverService>();
            return new KeyManagementService(_services.GetRequiredService<IKeyRepository>(), _services.GetRequiredService<IKeyTimelineRepository>(),
                _services.GetRequiredService<ILanguageFileGenerationHistoryRepository>(), Mock.Of<IValidator<KeyModel>>(),
                NullLogger<KeyManagementService>.Instance, languages.Object, modules, Mock.Of<IMessageClient>(), Mock.Of<IAssistantService>(),
                storage, new StorageHelper(NullLogger<StorageHelper>.Instance, storage), _services, Mock.Of<INotificationService>(),
                _services.GetRequiredService<IGlossaryRepository>());
        }

        private async Task<(double P50, double P95)> MeasureAsync(string operation, int warmUps, int runs, Func<int, Task> arrange, Func<int, Task> act)
        {
            var times = new List<double>(runs);
            for (var i = 0; i < warmUps + runs; i++)
            {
                await arrange(i);
                var watch = Stopwatch.StartNew();
                await act(i);
                watch.Stop();
                if (i >= warmUps) times.Add(watch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            var p50 = times[(int)Math.Ceiling(0.50 * times.Count) - 1];
            var p95 = times[(int)Math.Ceiling(0.95 * times.Count) - 1];
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"BENCH|{operation}|{runs}|p50 {p50:F1}|p95 {p95:F1}"));
            return (p50, p95);
        }

        [UilmCleanupPerfFact]
        public async Task Bench_CleanupOperations()
        {
            await _fixture.LoadAsync(Tenant);
            var runs = Runs("BLOCKS_UILM_CLEANUP_PERF_RUNS", 50);
            var publishRuns = Runs("BLOCKS_UILM_CLEANUP_PERF_PUBLISH_RUNS", 10);
            var modules = ModuleService();
            var all = UilmCleanupFixture.LanguageCodes.Append(UilmFile.KeyLanguage).ToList();

            // Module delete, no keys: 1 module with 21 pointers.
            await MeasureAsync("module-delete-no-keys", WarmUps, runs,
                async i =>
                {
                    await _fixture.ModuleRows.InsertOneAsync(UilmCleanupFixture.Module($"del-{i}", $"deleted-{i}", Tenant));
                    await _fixture.InsertPointersAsync($"deleted-{i}", all, version: 1);
                },
                async i => (await modules.DeleteModuleAsync(new DeleteModuleRequest { ItemId = $"del-{i}" })).IsSuccess.Should().BeTrue());

            // Module delete, moving 1,000 keys into an empty target module.
            await MeasureAsync("module-delete-move-1000", WarmUps, runs,
                async i =>
                {
                    await _fixture.ModuleRows.InsertManyAsync(new[]
                    {
                        UilmCleanupFixture.Module($"mv-{i}", $"moved-{i}", Tenant),
                        UilmCleanupFixture.Module($"mvt-{i}", $"moved-target-{i}", Tenant)
                    });
                    await _fixture.KeyRows.InsertManyAsync(UilmCleanupFixture.Keys($"mv-{i}", $"mv{i}", UilmCleanupFixture.KeysPerModule, Tenant));
                    await _fixture.InsertPointersAsync($"moved-{i}", all, version: 1);
                },
                async i => (await modules.DeleteModuleAsync(new DeleteModuleRequest { ItemId = $"mv-{i}", TargetModuleId = $"mvt-{i}" })).IsSuccess.Should().BeTrue());

            // Language delete: de-DE in 200 modules (200 pointers when the cleanup runs).
            var languages = LanguageService();
            await MeasureAsync("language-delete", WarmUps, runs,
                async _ =>
                {
                    await _fixture.LanguageRows.DeleteManyAsync(l => l.LanguageCode == "de-DE");
                    await _fixture.LanguageRows.InsertOneAsync(UilmCleanupFixture.Language("de-DE", Tenant, isDefault: false));
                    for (var m = 0; m < UilmCleanupFixture.Modules; m++)
                        await _fixture.InsertPointersAsync(UilmCleanupFixture.ModuleName(m), new[] { "de-DE" }, version: 1);
                },
                async _ => (await languages.DeleteAsync(new DeleteLanguageRequest { LanguageName = "Language de-DE" })).IsSuccess.Should().BeTrue());
            // Restore the language's pointers and row for the publish rows.
            await _fixture.LanguageRows.InsertOneAsync(UilmCleanupFixture.Language("de-DE", Tenant, isDefault: false));

            // The publish rows run with fewer keys per module (BLOCKS_UILM_CLEANUP_PERF_PUBLISH_KEYS, default 100): with
            // 1,000 keys, one publish rewrites about 130 MB of content and the local test MongoDB stops answering.
            var publishKeys = Runs("BLOCKS_UILM_CLEANUP_PERF_PUBLISH_KEYS", 100);
            await _fixture.KeyRows.DeleteManyAsync(FilterDefinition<BlocksLanguageKey>.Empty);
            for (var m = 0; m < UilmCleanupFixture.Modules; m++)
                await _fixture.KeyRows.InsertManyAsync(UilmCleanupFixture.Keys(UilmCleanupFixture.ModuleId(m), $"p{m}", publishKeys, Tenant));
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"BENCH|publish-keys-per-module|{publishKeys}"));
            var keys = KeyService(modules);
            var publish = new GenerateUilmFilesEvent { Guid = "bench", ProjectKey = Tenant };
            await MeasureAsync("full-publish-no-orphans", PublishWarmUps, publishRuns,
                _ => Task.CompletedTask,
                async _ => (await keys.GenerateAsync(publish)).Should().BeTrue());

            await MeasureAsync("full-publish-50-orphans", PublishWarmUps, publishRuns,
                _ => _fixture.InsertOrphansAsync(),
                async _ => (await keys.GenerateAsync(publish)).Should().BeTrue());
        }
    }
}
