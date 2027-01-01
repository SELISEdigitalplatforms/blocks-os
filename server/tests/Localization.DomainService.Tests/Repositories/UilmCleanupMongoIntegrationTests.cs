using System.Collections.Concurrent;
using Blocks.Genesis;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.UilmStorage;
using Localization.DomainService.Services;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>
    /// The published-file cleanup against local MongoDB (EphemeralMongo through Blocks.TestSupport): which rows go, which
    /// stay, the ledger retire, tenant isolation and the database commands of spec section 5 (H1, H2, H4, H7, C3, C7,
    /// C13, C15, C16).
    /// </summary>
    public sealed class UilmCleanupMongoIntegrationTests : IDisposable
    {
        private const string TenantA = "cleanup-tenant-a";
        private const string TenantB = "cleanup-tenant-b";

        private readonly MongoClient _client;
        private readonly string _databaseA = "blocks_uilmclean_a_" + Guid.NewGuid().ToString("N");
        private readonly string _databaseB = "blocks_uilmclean_b_" + Guid.NewGuid().ToString("N");
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly ManualTimeProvider _time = new();
        private readonly ConcurrentQueue<(string Command, string Collection)> _commands = new();
        /// <summary>Runs synchronously when a <c>delete</c> on UilmFiles starts: after the cleanup's read, before its delete.</summary>
        private Action? _beforeDelete;

        public UilmCleanupMongoIntegrationTests()
        {
            TestBlocksContext.Set(TenantA);
            var settings = MongoClientSettings.FromConnectionString(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<MongoDB.Driver.Core.Events.CommandStartedEvent>(e =>
            {
                if (e.DatabaseNamespace?.DatabaseName != _databaseA) return;
                var collection = e.Command.TryGetValue(e.CommandName, out var target) && target.IsString ? target.AsString : "";
                _commands.Enqueue((e.CommandName, collection));
                if (e.CommandName == "delete" && collection == "UilmFiles") Interlocked.Exchange(ref _beforeDelete, null)?.Invoke();
            });
            _client = new MongoClient(settings);
            var a = _client.GetDatabase(_databaseA);
            var b = _client.GetDatabase(_databaseB);
            a.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            _provider.Setup(x => x.GetDatabase(TenantA)).Returns(a);
            _provider.Setup(x => x.GetDatabase(TenantB)).Returns(b);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseA);
            _client.DropDatabase(_databaseB);
            _client.Dispose();
        }

        private DateTime Now => _time.GetUtcNow().UtcDateTime;
        private IMongoDatabase Database(string tenant) => _client.GetDatabase(tenant == TenantA ? _databaseA : _databaseB);
        private IMongoCollection<UilmFile> UilmFiles(string tenant = TenantA) => Database(tenant).GetCollection<UilmFile>("UilmFiles");
        private IMongoCollection<UilmStoredFile> Ledger(string tenant = TenantA) => Database(tenant).GetCollection<UilmStoredFile>(UilmStoredFileRepository.CollectionName);
        private IMongoCollection<BlocksLanguageModule> Modules(string tenant = TenantA) => Database(tenant).GetCollection<BlocksLanguageModule>("BlocksLanguageModules");
        private IMongoCollection<BlocksLanguageKey> Keys(string tenant = TenantA) => Database(tenant).GetCollection<BlocksLanguageKey>("BlocksLanguageKeys");

        private KeyRepository KeyRepository() => new(_provider.Object, NullLogger<KeyRepository>.Instance);

        private UilmPublishedFileCleaner Cleaner() => new(KeyRepository(), new ModuleRepository(_provider.Object), new UilmStoredFileRepository(_provider.Object),
            new UilmStorageInfrastructure(new UilmStorageOptions(), Mock.Of<IHttpClientFactory>(), _time), NullLogger<UilmPublishedFileCleaner>.Instance);

        private static readonly string[] _languages = { "en-US", "de-DE", UilmFile.KeyLanguage };

        /// <summary>Pointers with Live ledger files; <paramref name="publishedAt"/> null writes legacy-style rows without it.</summary>
        private async Task SeedAsync(string module, int? version, DateTime? publishedAt, string tenant = TenantA, IEnumerable<string>? languages = null)
        {
            var rows = (languages ?? _languages).Select(l => new UilmFile
            {
                Id = UilmFile.PointerId(module, l), ModuleName = module, Language = l, Content = "{}",
                FileId = $"f-{module}-{l}", Version = version, PublishedAt = publishedAt
            }).ToList();
            await UilmFiles(tenant).InsertManyAsync(rows);
            await Ledger(tenant).InsertManyAsync(rows.Select(r => new UilmStoredFile
            {
                Id = r.FileId!, ModuleName = module, Language = r.Language, State = UilmStoredFileState.Live, CreatedAt = Now.AddDays(-1)
            }));
        }

        private Task SeedModuleAsync(string id, string name, string tenant = TenantA) =>
            Modules(tenant).InsertOneAsync(new BlocksLanguageModule { ItemId = id, ModuleName = name, Name = name, TenantId = tenant });

        private async Task<List<string>> IdsAsync(string tenant = TenantA) =>
            (await UilmFiles(tenant).Find(FilterDefinition<UilmFile>.Empty).ToListAsync()).Select(f => f.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();

        private async Task<Dictionary<string, UilmStoredFile>> LedgerAsync(string tenant = TenantA) =>
            (await Ledger(tenant).Find(FilterDefinition<UilmStoredFile>.Empty).ToListAsync()).ToDictionary(f => f.Id);

        /// <summary>The data commands since the last call (index creation, which runs once per collection, left out).</summary>
        private List<(string Command, string Collection)> TakeCommands()
        {
            var taken = new List<(string, string)>();
            while (_commands.TryDequeue(out var command))
            {
                if (command.Command is "createIndexes" or "listIndexes") continue;
                taken.Add(command);
            }
            return taken;
        }

        /// <summary>Lets the fire-and-forget index creation of the UilmFiles collection finish before commands are counted.</summary>
        private async Task WarmAsync()
        {
            await KeyRepository().GetUilmFilesOfModuleAsync("warm-up");
            await Task.Delay(300);
            TakeCommands();
        }

        // ---- Module ----

        [Fact]
        public async Task RemoveModule_RemovesEveryRowOfTheName_LegacyIncluded_RetiresTheFiles_H1_H3()
        {
            await SeedAsync("Checkout", 3, Now.AddMinutes(-10));
            await UilmFiles().InsertOneAsync(new UilmFile { Id = "legacy-random-id", ModuleName = "Checkout", Language = "en-US", Content = "{}" });
            await SeedAsync("checkout", 3, Now.AddMinutes(-10), languages: new[] { "en-US" });
            await SeedAsync("Billing", 3, Now.AddMinutes(-10));

            var result = await Cleaner().RemoveModuleAsync("Checkout", Now);

            result.Should().Be(new UilmCleanupResult(4, 3, 0));
            (await IdsAsync()).Should().Equal("Billing|de-DE", "Billing|en-US", "Billing|key", "checkout|en-US");
            var ledger = await LedgerAsync();
            ledger["f-Checkout-en-US"].State.Should().Be(UilmStoredFileState.Retired);
            ledger["f-Checkout-en-US"].DeleteAfter.Should().Be(Now + TimeSpan.FromHours(24));
            ledger["f-Checkout-key"].State.Should().Be(UilmStoredFileState.Retired);
            ledger["f-checkout-en-US"].State.Should().Be(UilmStoredFileState.Live, "module names match ordinally");
            ledger["f-Billing-en-US"].State.Should().Be(UilmStoredFileState.Live);
        }

        [Fact]
        public async Task RemoveModule_KeepsRowsPublishedAtOrAfterTheCutoff_C3()
        {
            var cutoff = Now;
            await SeedAsync("Checkout", 3, cutoff.AddSeconds(-1), languages: new[] { "en-US" });
            await SeedAsync("Checkout", 4, cutoff, languages: new[] { "de-DE" });
            await SeedAsync("Checkout", 5, cutoff.AddSeconds(1), languages: new[] { "key" });

            (await Cleaner().RemoveModuleAsync("Checkout", cutoff)).RemovedPointers.Should().Be(1);

            (await IdsAsync()).Should().Equal("Checkout|de-DE", "Checkout|key");
            (await LedgerAsync())["f-Checkout-de-DE"].State.Should().Be(UilmStoredFileState.Live);
        }

        [Fact]
        public async Task RemoveModule_IssuesOneFindOneDeleteManyAndOneLedgerUpdate_C15()
        {
            await SeedAsync("Checkout", 3, Now.AddMinutes(-1), languages: Enumerable.Range(0, 20).Select(i => $"l{i}").Append("key"));
            await WarmAsync();

            (await Cleaner().RemoveModuleAsync("Checkout", Now)).RemovedPointers.Should().Be(21);

            TakeCommands().Should().Equal(("find", "UilmFiles"), ("delete", "UilmFiles"), ("update", UilmStoredFileRepository.CollectionName));
        }

        [Fact]
        public async Task RemoveModule_OnlyInTheCallersTenant_C13()
        {
            await SeedAsync("Checkout", 3, Now.AddMinutes(-1));
            await SeedAsync("Checkout", 3, Now.AddMinutes(-1), tenant: TenantB);

            await Cleaner().RemoveModuleAsync("Checkout", Now);

            (await IdsAsync()).Should().BeEmpty();
            (await IdsAsync(TenantB)).Should().HaveCount(3);
            (await LedgerAsync(TenantB)).Values.Should().OnlyContain(f => f.State == UilmStoredFileState.Live);
        }

        [Fact]
        public async Task RemoveModule_AFileIdTheLedgerDoesNotKnow_ChangesNothingThere()
        {
            await UilmFiles().InsertOneAsync(new UilmFile { Id = "Copied|en-US", ModuleName = "Copied", Language = "en-US", Content = "{}", FileId = "unknown", Version = 1 });

            (await Cleaner().RemoveModuleAsync("Copied", Now)).Should().Be(new UilmCleanupResult(1, 1, 0));

            (await IdsAsync()).Should().BeEmpty();
            (await Ledger().CountDocumentsAsync(FilterDefinition<UilmStoredFile>.Empty)).Should().Be(0);
        }

        // ---- Language ----

        [Fact]
        public async Task RemoveLanguage_RemovesThatLanguageInEveryModule_AndNothingElse_H4()
        {
            await SeedAsync("a", 3, Now.AddMinutes(-1));
            await SeedAsync("b", 3, Now.AddMinutes(-1));
            await UilmFiles().InsertOneAsync(new UilmFile { Id = "legacy-de", ModuleName = "c", Language = "de-DE", Content = "{}" });

            var result = await Cleaner().RemoveLanguageAsync("de-DE", Now);

            result.Should().Be(new UilmCleanupResult(3, 2, 0));
            (await IdsAsync()).Should().Equal("a|en-US", "a|key", "b|en-US", "b|key");
            var ledger = await LedgerAsync();
            ledger["f-a-de-DE"].State.Should().Be(UilmStoredFileState.Retired);
            ledger["f-b-de-DE"].State.Should().Be(UilmStoredFileState.Retired);
            ledger.Values.Where(f => f.Language != "de-DE").Should().OnlyContain(f => f.State == UilmStoredFileState.Live);
        }

        [Fact]
        public async Task RemoveLanguage_KeepsARowOfTheSameCodePublishedAfterTheDelete_C3()
        {
            var cutoff = Now;
            await SeedAsync("a", 3, cutoff.AddSeconds(-1), languages: new[] { "de-DE" });
            await SeedAsync("b", 4, cutoff.AddSeconds(2), languages: new[] { "de-DE" });

            (await Cleaner().RemoveLanguageAsync("de-DE", cutoff)).RemovedPointers.Should().Be(1);

            (await IdsAsync()).Should().Equal("b|de-DE");
        }

        // ---- Prune (full publish) ----

        [Fact]
        public async Task Prune_RemovesRowsOfNamesThatNoLongerExist_OlderThanTheRun_ARenameIncluded_H7_H8()
        {
            await SeedModuleAsync("m1", "Payments");
            await SeedAsync("Payments", 42, Now.AddSeconds(-1));
            await SeedAsync("Billing", 41, Now.AddDays(-1));
            await UilmFiles().InsertOneAsync(new UilmFile { Id = "legacy-billing", ModuleName = "Billing", Language = "en-US", Content = "{}" });

            var result = await Cleaner().RemoveDeletedModulesAsync(42);

            result.Should().Be(new UilmCleanupResult(4, 3, 0));
            (await IdsAsync()).Should().Equal("Payments|de-DE", "Payments|en-US", "Payments|key");
            (await LedgerAsync()).Values.Where(f => f.ModuleName == "Billing").Should().OnlyContain(f => f.State == UilmStoredFileState.Retired);
            (await LedgerAsync()).Values.Where(f => f.ModuleName == "Payments").Should().OnlyContain(f => f.State == UilmStoredFileState.Live);
        }

        [Fact]
        public async Task Prune_KeepsRowsOfAConcurrentRunWithTheSameOrAHigherVersion_OrWrittenAfterItStarted_C7()
        {
            await SeedModuleAsync("m1", "Payments");
            await SeedAsync("SameVersion", 42, Now.AddDays(-1), languages: new[] { "en-US" });
            await SeedAsync("HigherVersion", 43, Now.AddDays(-1), languages: new[] { "en-US" });
            await SeedAsync("WrittenLater", 41, Now.AddSeconds(1), languages: new[] { "en-US" });
            await SeedAsync("Stale", 41, Now.AddDays(-1), languages: new[] { "en-US" });

            (await Cleaner().RemoveDeletedModulesAsync(42)).RemovedPointers.Should().Be(1);

            (await IdsAsync()).Should().Equal("HigherVersion|en-US", "SameVersion|en-US", "WrittenLater|en-US");
        }

        [Fact]
        public async Task Prune_EmptyModuleList_RemovesNothing_C4()
        {
            await SeedAsync("Billing", 1, Now.AddDays(-1));

            (await Cleaner().RemoveDeletedModulesAsync(42)).Should().Be(default(UilmCleanupResult));

            (await IdsAsync()).Should().HaveCount(3);
        }

        [Fact]
        public async Task Prune_OnlyInTheJobsTenant_C13()
        {
            await SeedModuleAsync("m1", "Payments");
            await SeedAsync("Billing", 1, Now.AddDays(-1));
            await SeedModuleAsync("m1", "Payments", TenantB);
            await SeedAsync("Billing", 1, Now.AddDays(-1), TenantB);

            await Cleaner().RemoveDeletedModulesAsync(42);

            (await IdsAsync()).Should().BeEmpty();
            (await IdsAsync(TenantB)).Should().HaveCount(3);
        }

        [Fact]
        public async Task Prune_NoOrphans_IsOneModuleReadAndOneFind_C15()
        {
            await SeedModuleAsync("m1", "Payments");
            await SeedAsync("Payments", 42, Now.AddSeconds(-1));
            await WarmAsync();

            (await Cleaner().RemoveDeletedModulesAsync(42)).Should().Be(default(UilmCleanupResult));

            TakeCommands().Should().Equal(("find", "BlocksLanguageModules"), ("find", "UilmFiles"));
        }

        [Fact]
        public async Task Prune_1050Orphans_IsThreePagesOfFindDeleteAndLedgerUpdate_C15()
        {
            await SeedModuleAsync("m1", "Payments");
            var languages = Enumerable.Range(0, 20).Select(i => $"l{i}").Append("key").ToList();
            for (var i = 0; i < 50; i++) await SeedAsync($"orphan-{i:D2}", 1, Now.AddDays(-1), languages: languages);
            await WarmAsync();

            (await Cleaner().RemoveDeletedModulesAsync(42)).Should().Be(new UilmCleanupResult(1_050, 1_050, 0));

            var page = new[] { ("find", "UilmFiles"), ("delete", "UilmFiles"), ("update", UilmStoredFileRepository.CollectionName) };
            TakeCommands().Should().Equal(new[] { ("find", "BlocksLanguageModules") }.Concat(page).Concat(page).Concat(page));
            (await IdsAsync()).Should().BeEmpty();
        }

        [Fact]
        public async Task Prune_RemovesAtMost10000_AndCountsTheRest_C16()
        {
            await SeedModuleAsync("m1", "Payments");
            var rows = Enumerable.Range(0, 10_250).Select(i => new UilmFile
            {
                Id = $"orphan-{i / 50}|l{i % 50}", ModuleName = $"orphan-{i / 50}", Language = $"l{i % 50}", Content = "{}", Version = 1, PublishedAt = Now.AddDays(-1)
            }).ToList();
            await UilmFiles().InsertManyAsync(rows);

            var first = await Cleaner().RemoveDeletedModulesAsync(42);
            var second = await Cleaner().RemoveDeletedModulesAsync(43);

            first.Should().Be(new UilmCleanupResult(10_000, 0, 250));
            second.Should().Be(new UilmCleanupResult(250, 0, 0));
            (await IdsAsync()).Should().BeEmpty();
        }

        // ---- Repository race: a row replaced between the read and the delete stays ----

        [Fact]
        public async Task Delete_ARowReplacedByANewerPublishAfterTheRead_StaysAndIsNotReturned_C7()
        {
            await SeedAsync("Checkout", 3, Now.AddMinutes(-5));
            // A second client, so the replacement does not wait on the cleanup's own connection.
            using var other = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            var otherFiles = other.GetDatabase(_databaseA).GetCollection<UilmFile>("UilmFiles");
            var newer = Now.AddMinutes(1);
            _beforeDelete = () => otherFiles.ReplaceOne(f => f.Id == "Checkout|en-US", new UilmFile
            {
                Id = "Checkout|en-US", ModuleName = "Checkout", Language = "en-US", Content = "{}", FileId = "f-new", Version = 9, PublishedAt = newer
            });

            var removed = await KeyRepository().DeleteUilmFilesOfModuleAsync("Checkout", Now);

            removed.Select(r => r.Id).Should().BeEquivalentTo("Checkout|de-DE", "Checkout|key");
            (await UilmFiles().Find(f => f.Id == "Checkout|en-US").SingleAsync()).Version.Should().Be(9);
        }
    }
}
