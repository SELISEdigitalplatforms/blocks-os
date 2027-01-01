using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Blocks.Genesis;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;
using StorageDriver;
using Xunit;
using Xunit.Abstractions;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests.Services.Key
{
    /// <summary>Runs only when BLOCKS_KEY_INTEGRITY_PERF=1: seeding the workload takes a while and about 1 GB of MongoDB.</summary>
    internal sealed class KeyIntegrityPerfFactAttribute : FactAttribute
    {
        public KeyIntegrityPerfFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("BLOCKS_KEY_INTEGRITY_PERF") != "1")
            {
                Skip = "Set BLOCKS_KEY_INTEGRITY_PERF=1 to run the key integrity benchmark.";
            }
        }
    }

    /// <summary>
    /// SPEC42 §5 benchmark (C23): one tenant with 50,000 keys in 20 modules, 10 resources of 40 characters each, on
    /// EphemeralMongo. Each single-call row runs 20 warm-up and 200 measured calls, each bulk row 10 measured calls; the
    /// output is p50 and p95 service time and the database commands per call, by name. Run on <c>dev</c> before the change
    /// (P0) and on the branch, and put both tables in the PR:
    /// <c>BLOCKS_KEY_INTEGRITY_PERF=1 dotnet test server/tests/Localization.DomainService.Tests -c Release --filter "FullyQualifiedName~KeyIntegrityBenchmark"</c>.
    /// Only the budgets that need no baseline are asserted here (command counts); the time budgets are deltas from P0.
    /// </summary>
    public sealed class KeyIntegrityBenchmarkTests : IDisposable
    {
        private const int Modules = 20;
        private const int KeysPerModule = 2_500;
        private const int Cultures = 10;
        private const int WarmUp = 20;
        private const int Measured = 200;
        private const int BulkRuns = 10;

        private readonly ITestOutputHelper _output;
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec42_perf_" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly ConcurrentDictionary<string, int> _commands = new();
        private readonly KeyRepository _repository;
        private readonly KeyManagementService _service;
        private readonly StringBuilder _table = new("| Operation | p50 ms | p95 ms | DB commands per call |\n|---|---|---|---|\n");

        public KeyIntegrityBenchmarkTests(ITestOutputHelper output)
        {
            _output = output;
            TestBlocksContext.Set("spec42-perf");
            var settings = MongoClientSettings.FromConnectionString(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<MongoDB.Driver.Core.Events.CommandStartedEvent>(e =>
            {
                if (e.DatabaseNamespace?.DatabaseName == _databaseName) _commands.AddOrUpdate(e.CommandName, 1, (_, n) => n + 1);
            });
            _client = new MongoClient(settings);
            _database = _client.GetDatabase(_databaseName);
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_database);
            _repository = new KeyRepository(provider.Object, NullLogger<KeyRepository>.Instance);

            var modules = new Mock<IModuleManagementService>();
            ModuleMocks.AllExist(modules, Enumerable.Range(0, Modules).Select(ModuleId).ToArray());
            var validator = new Mock<IValidator<KeyModel>>();
            validator.Setup(v => v.ValidateAsync(It.IsAny<KeyModel>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ValidationResult());
            var storageDriver = new Mock<IStorageDriverService>();
            _service = new KeyManagementService(_repository, new Mock<IKeyTimelineRepository>().Object, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                validator.Object, NullLogger<KeyManagementService>.Instance, new Mock<ILanguageManagementService>().Object, modules.Object,
                new Mock<IMessageClient>().Object, new Mock<IAssistantService>().Object, storageDriver.Object,
                new StorageHelper(NullLogger<StorageHelper>.Instance, storageDriver.Object), new Mock<IServiceProvider>().Object,
                new Mock<INotificationService>().Object, new Mock<IGlossaryRepository>().Object);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private static string ModuleId(int i) => "perf-m" + i.ToString("D2", CultureInfo.InvariantCulture);
        private static string KeyId(int module, int key) => $"perf-{module:D2}-{key:D4}";

        private static Resource[] Resources(string seed) => Enumerable.Range(0, Cultures)
            .Select(c => new Resource { Culture = "c" + c, Value = (seed + " value " + c).PadRight(40, '.') }).ToArray();

        private async Task SeedAsync()
        {
            var keys = _database.GetCollection<BlocksLanguageKey>(LocalizationUniquenessRepository.KeyCollectionName);
            for (var m = 0; m < Modules; m++)
            {
                await keys.InsertManyAsync(Enumerable.Range(0, KeysPerModule).Select(k => new BlocksLanguageKey
                {
                    ItemId = KeyId(m, k), KeyName = "key." + k, ModuleId = ModuleId(m), TenantId = "spec42-perf",
                    CreateDate = DateTime.UtcNow, LastUpdateDate = DateTime.UtcNow, Resources = Resources("k" + k), Routes = new List<string>(),
                }));
            }
        }

        private async Task<BlocksLanguageKey> StoredAsync(string id) => (await _repository.GetKeysByIdsAsync(new[] { id })).Single();

        private static KeyModel Edit(BlocksLanguageKey stored, bool guarded) => new()
        {
            ItemId = stored.ItemId, KeyName = stored.KeyName, ModuleId = stored.ModuleId,
            Resources = Resources("edit " + Guid.NewGuid().ToString("N")[..6]),
            ExpectedLastUpdateDate = guarded ? stored.LastUpdateDate : null,
        };

        /// <summary>Runs <paramref name="call"/> (warm-up calls are not measured) and adds a row; returns commands per measured call.</summary>
        private async Task<double> MeasureAsync(string operation, int warmUp, int runs, Func<int, Task> call)
        {
            for (var i = 0; i < warmUp; i++) await call(-1 - i);
            _commands.Clear();
            var times = new List<double>(runs);
            for (var i = 0; i < runs; i++)
            {
                var watch = Stopwatch.StartNew();
                await call(i);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            var perCall = _commands.Values.Sum() / (double)runs;
            var byName = string.Join(", ", _commands.OrderBy(c => c.Key).Select(c => $"{c.Key} {c.Value / (double)runs:0.##}"));
            _table.Append(CultureInfo.InvariantCulture, $"| {operation} | {Percentile(times, 0.50):0.0} | {Percentile(times, 0.95):0.0} | {perCall:0.##} ({byName}) |\n");
            return perCall;
        }

        private static double Percentile(List<double> sorted, double p) => sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];

        [KeyIntegrityPerfFact]
        public async Task Key_integrity_workload()
        {
            await SeedAsync();

            var plain = await MeasureAsync("SaveKeyAsync, update, no expectedLastUpdateDate", WarmUp, Measured, async i =>
                (await _service.SaveKeyAsync(Edit(await StoredAsync(KeyId(0, Math.Abs(i) % KeysPerModule)), guarded: false))).Success.Should().BeTrue());
            var guardedCommands = await MeasureAsync("SaveKeyAsync, update with expectedLastUpdateDate", WarmUp, Measured, async i =>
                (await _service.SaveKeyAsync(Edit(await StoredAsync(KeyId(1, Math.Abs(i) % KeysPerModule)), guarded: true))).Success.Should().BeTrue());
            await MeasureAsync("SaveKeyAsync, create", WarmUp, Measured, async i =>
                (await _service.SaveKeyAsync(new KeyModel { ItemId = "", IsNewKey = true, KeyName = "new." + Guid.NewGuid().ToString("N"), ModuleId = ModuleId(2), Resources = Resources("new") })).Success.Should().BeTrue());

            // A guarded save adds 0 round trips on success (the read it checks is the one the save already made).
            guardedCommands.Should().BeLessThanOrEqualTo(plain);

            var bulkPlain = await MeasureAsync("SaveKeysAsync, 10,000 items, none with the field", 0, BulkRuns, async run =>
            {
                // 10,000 distinct keys: 4 whole modules, alternating between two sets.
                var modules = Enumerable.Range(3 + (run % 2) * 4, 4).ToList();
                var stored = await _repository.GetKeysByIdsAsync(modules.SelectMany(m => Enumerable.Range(0, KeysPerModule).Select(k => KeyId(m, k))).ToList());
                (await _service.SaveKeysAsync(stored.Select(k => Edit(k, guarded: false)).ToList())).Success.Should().BeTrue();
            });
            await MeasureAsync("SaveKeysAsync, 10,000 items, all with the field", 0, BulkRuns, async run =>
            {
                var modules = Enumerable.Range(11 + (run % 2) * 4, 4).ToList();
                var stored = await _repository.GetKeysByIdsAsync(modules.SelectMany(m => Enumerable.Range(0, KeysPerModule).Select(k => KeyId(m, k))).ToList());
                (await _service.SaveKeysAsync(stored.Select(k => Edit(k, guarded: true)).ToList())).Success.Should().BeTrue();
            });
            bulkPlain.Should().BeGreaterThan(0);

            await MeasureAsync("GetKeysByKeyNamesAsync, 10,000 names", WarmUp / 4, Measured / 4, async _ =>
                await _service.GetKeysByKeyNamesAsync(new GetKeysByKeyNamesRequest { KeyNames = Enumerable.Range(0, 10_000).Select(k => "key." + (k % KeysPerModule)).ToArray() }));

            var deleteIndex = 0;
            _commands.Clear();
            var deleteCommands = await MeasureAsync("DeleteAsync", WarmUp, Measured, async _ =>
                (await _service.DeleteAsync(new DeleteKeyRequest { ItemId = KeyId(19, deleteIndex++) })).IsSuccess.Should().BeTrue());
            // One command for the key (FindOneAndDelete) instead of two reads and a delete; the timeline is mocked.
            deleteCommands.Should().Be(1);

            _output.WriteLine(_table.ToString());
        }
    }
}
