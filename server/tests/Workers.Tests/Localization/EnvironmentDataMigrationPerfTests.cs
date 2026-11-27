using System.Diagnostics;
using Blocks.Genesis;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Events;
using Localization.Worker.Consumers;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit.Abstractions;

namespace Workers.Tests.LocalizationHost
{
    /// <summary>Runs only when BLOCKS_MIGRATION_PERF=1: the workloads take minutes and need a few GB of MongoDB.</summary>
    public sealed class MigrationPerfTheoryAttribute : TheoryAttribute
    {
        public MigrationPerfTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable("BLOCKS_MIGRATION_PERF") != "1")
            {
                Skip = "Set BLOCKS_MIGRATION_PERF=1 to run the environment data migration performance workloads.";
            }
        }
    }

    /// <summary>
    /// Timing and memory of one environment data migration on the workloads of SPEC8 §5. Run one workload per
    /// process (filter on the workload name), in Release, so the process peak working set belongs to it:
    /// <c>BLOCKS_MIGRATION_PERF=1 dotnet test server/tests/Workers.Tests -c Release --filter "Category=MigrationPerf&amp;DisplayName~W1"</c>.
    /// It uses only APIs that also exist before the batching change, so the same file captures the baseline.
    /// </summary>
    [Trait("Category", "MigrationPerf")]
    public sealed class EnvironmentDataMigrationPerfTests : IDisposable
    {
        private const int Runs = 3;
        private const int ModuleCount = 20;
        private const int SeedChunk = 10_000;

        private readonly ITestOutputHelper _output;
        private readonly MongoClient _client = new(MongoIntegrationFixture.ConnectionString);
        private readonly string _runTag = Guid.NewGuid().ToString("N")[..10];
        private readonly List<string> _databases = new();
        private readonly Dictionary<string, IMongoDatabase> _tenants = new();
        private readonly Mock<IDbContextProvider> _provider = new();

        public EnvironmentDataMigrationPerfTests(ITestOutputHelper output)
        {
            _output = output;
            _provider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns((string tenant) => _tenants[tenant]);
        }

        public void Dispose()
        {
            BlocksContext.ClearContext();
            foreach (var name in _databases)
            {
                _client.DropDatabase(name);
            }
            _client.Dispose();
        }

        private string NewTenant(string role)
        {
            var tenant = $"{role}_{Guid.NewGuid():N}"[..20];
            var name = $"edm_perf_{_runTag}_{_databases.Count}";
            _databases.Add(name);
            _tenants[tenant] = _client.GetDatabase(name);
            return tenant;
        }

        [MigrationPerfTheory]
        [InlineData("W1", 50_000, 25_000, true)]
        [InlineData("W2", 250_000, 0, true)]
        [InlineData("W3", 50_000, 25_000, false)]
        public async Task Workload(string workload, int sourceKeys, int targetKeys, bool overwrite)
        {
            var durations = new List<TimeSpan>();
            for (var run = 0; run < Runs; run++)
            {
                var owner = NewTenant("owner");
                var source = NewTenant("src");
                var target = NewTenant("tgt");
                await SeedAsync(source, target, sourceKeys, targetKeys);

                TestBlocksContext.Set(owner);
                var consumer = new EuroLMEnvironmentDataMigrationEventConsumer(
                    Mock.Of<IKeyManagementService>(),
                    new EnvironmentDataMigrationRepository(_provider.Object),
                    NullLogger<EuroLMEnvironmentDataMigrationEventConsumer>.Instance,
                    Mock.Of<IMessageClient>(),
                    new LocalizationUniquenessRepository(_provider.Object, NullLogger<LocalizationUniquenessRepository>.Instance));

                var stopwatch = Stopwatch.StartNew();
                Exception? failure = null;
                try
                {
                    await consumer.Consume(new EnvironmentDataMigrationEvent
                    {
                        ProjectKey = source, TargetedProjectKey = target, ShouldOverWriteExistingData = overwrite, TrackerId = "perf"
                    });
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                stopwatch.Stop();
                durations.Add(stopwatch.Elapsed);

                var tracker = await _tenants[owner].GetCollection<BsonDocument>("MigrationTrackers")
                    .Find(new BsonDocument("_id", "perf")).SingleAsync();
                var completed = tracker["LanguageService"]["IsCompleted"].AsBoolean;
                var count = await _tenants[target].GetCollection<BsonDocument>("BlocksLanguageKeys").CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty);
                _output.WriteLine($"{workload} run {run + 1}: {stopwatch.Elapsed.TotalSeconds:F2} s, completed={completed}, target keys={count}" +
                                  (failure == null ? "" : $", failed: {failure.GetType().Name}: {Truncate(failure.Message)}"));

                failure.Should().BeNull();
                completed.Should().BeTrue();
                count.Should().Be(Math.Max(sourceKeys, targetKeys));

                await _client.DropDatabaseAsync(_tenants[source].DatabaseNamespace.DatabaseName);
                await _client.DropDatabaseAsync(_tenants[target].DatabaseNamespace.DatabaseName);
            }

            var median = durations.OrderBy(d => d).ElementAt(durations.Count / 2);
            var peak = Process.GetCurrentProcess().PeakWorkingSet64;
            _output.WriteLine($"{workload} RESULT: median {median.TotalSeconds:F2} s of {Runs}; peak working set {peak / (1024 * 1024)} MB");
        }

        private static string Truncate(string message) => message.Length <= 200 ? message : message[..200] + "…";

        /// <summary>
        /// Source keys spread over 20 modules with 3 cultures of about 40 characters; the target holds the first
        /// <paramref name="targetKeys"/> of the same keys. Inserted in chunks so seeding does not set the peak.
        /// </summary>
        private async Task SeedAsync(string source, string target, int sourceKeys, int targetKeys)
        {
            var date = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            BlocksLanguageModule Module(string id, int i) => new()
            {
                ItemId = id, ModuleName = $"module{i:D2}", Name = $"Module {i}", CreateDate = date, LastUpdateDate = date,
                CreatedBy = "perf", LastUpdatedBy = "perf", TenantId = "perf"
            };
            await _tenants[source].GetCollection<BlocksLanguageModule>("BlocksLanguageModules")
                .InsertManyAsync(Enumerable.Range(0, ModuleCount).Select(i => Module($"s-mod{i:D2}", i)));
            await _tenants[target].GetCollection<BlocksLanguageModule>("BlocksLanguageModules")
                .InsertManyAsync(Enumerable.Range(0, ModuleCount).Select(i => Module($"t-mod{i:D2}", i)));

            BlocksLanguageKey Key(string prefix, int i) => new()
            {
                ItemId = $"{prefix}-{i:D7}", ModuleId = $"{prefix}-mod{i % ModuleCount:D2}", KeyName = $"key_{i:D7}", Value = $"key {i}",
                Resources = new[] { "en", "de", "fr" }
                    .Select(c => new Resource { Culture = c, Value = $"{c} translation number {i:D7} padded to forty" })
                    .ToArray(),
                Routes = new List<string>(), CreateDate = date, LastUpdateDate = date,
                CreatedBy = "perf", LastUpdatedBy = "perf", TenantId = "perf"
            };
            await InsertChunkedAsync(source, sourceKeys, i => Key("s", i));
            await InsertChunkedAsync(target, targetKeys, i => Key("t", i));
        }

        private async Task InsertChunkedAsync(string tenant, int count, Func<int, BlocksLanguageKey> create)
        {
            var collection = _tenants[tenant].GetCollection<BlocksLanguageKey>("BlocksLanguageKeys");
            for (var start = 0; start < count; start += SeedChunk)
            {
                var chunk = Enumerable.Range(start, Math.Min(SeedChunk, count - start)).Select(create).ToList();
                await collection.InsertManyAsync(chunk, new InsertManyOptions { IsOrdered = false });
            }
        }
    }
}
