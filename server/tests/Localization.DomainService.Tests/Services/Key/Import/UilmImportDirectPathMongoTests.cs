using System.Net;
using System.Reflection;
using System.Text;
using Blocks.Genesis;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;
using StorageDriver;
using Xunit;
using BlocksLanguageKey = Localization.DomainService.Repositories.BlocksLanguageKey;
using KeyModel = Localization.DomainService.Services.Key;
using KeyTimeline = Localization.DomainService.Services.KeyTimeline;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>
    /// SPEC20 §6.1, §6.6 (direct path) and §6.7 against real MongoDB: the worker's import of JSON, CSV and XLSX through
    /// <see cref="KeyManagementService.ImportUilmFileWithResultAsync"/>, with its result counts and timeline entries.
    /// </summary>
    public sealed class UilmImportDirectPathMongoTests : IDisposable
    {
        private static readonly string[] _languages = { "en-US", "de-DE" };
        private static readonly string[] _italianOnly = { "it-IT" };
        private static readonly string[] _importEntries = { "UilmImport.Insert", "UilmImport.Update" };
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec20d_" + Guid.NewGuid().ToString("N");
        private readonly string _tenantId = "spec20d-tenant-" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly Mock<IStorageDriverService> _storage = new();
        private readonly List<KeyTimeline> _timeline = new();
        private (string Name, byte[] Content) _file;
        private readonly KeyRepository _repository;

        public UilmImportDirectPathMongoTests()
        {
            TestBlocksContext.Set(_tenantId);
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_database);
            _repository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync((GetFileRequest r) => new FileResponse { ItemId = r.FileId, Name = _file.Name, Url = "https://storage.test/" + r.FileId, SizeInBytes = _file.Content.LongLength });

            Modules.InsertOne(new BlocksLanguageModule { ItemId = "m1", ModuleName = "web" });
            Keys.InsertOne(new BlocksLanguageKey
            {
                ItemId = "k1", ModuleId = "m1", KeyName = "btn.save", Value = string.Empty, IsPartiallyTranslated = true,
                Resources = new[] { new Resource { Culture = "en-US", Value = "Save", CharacterLength = 4 }, new Resource { Culture = "de-DE", Value = "Speichern", CharacterLength = 9 } },
                LastUpdateDate = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc),
            });
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private IMongoCollection<BlocksLanguageModule> Modules => _database.GetCollection<BlocksLanguageModule>("BlocksLanguageModules");
        private IMongoCollection<BlocksLanguageKey> Keys => _database.GetCollection<BlocksLanguageKey>("BlocksLanguageKeys");

        private sealed class Handler : HttpMessageHandler
        {
            private readonly Func<byte[]> _content;
            public Handler(Func<byte[]> content) => _content = content;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_content()) });
        }

        private KeyManagementService Service(IKeyRepository? repository = null)
        {
            var http = new Mock<IHttpClientFactory>();
            http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new Handler(() => _file.Content)));
            var provider = new Mock<IServiceProvider>();
            provider.Setup(p => p.GetService(typeof(IHttpClientFactory))).Returns(http.Object);
            var languages = new Mock<ILanguageManagementService>();
            languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(new List<Language> { new() { LanguageCode = "en-US", LanguageName = "English" }, new() { LanguageCode = "de-DE", LanguageName = "German" } });
            var timeline = new Mock<IKeyTimelineRepository>();
            timeline.Setup(t => t.SaveKeyTimelineAsync(It.IsAny<KeyTimeline>())).Callback<KeyTimeline>(_timeline.Add).Returns(Task.CompletedTask);
            timeline.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>()))
                .Callback<List<KeyTimeline>, string>((rows, _) => _timeline.AddRange(rows)).Returns(Task.CompletedTask);

            return new KeyManagementService(repository ?? _repository, timeline.Object, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object, NullLogger<KeyManagementService>.Instance, languages.Object,
                new Mock<IModuleManagementService>().Object, new Mock<IMessageClient>().Object, new Mock<IAssistantService>().Object,
                _storage.Object, new StorageHelper(NullLogger<StorageHelper>.Instance, _storage.Object), provider.Object,
                new Mock<INotificationService>().Object, new Mock<IGlossaryRepository>().Object);
        }

        private Task<UilmImportResult> Import(string name, string content, string? contentHash = null) => Import(name, Encoding.UTF8.GetBytes(content), contentHash);

        private Task<UilmImportResult> Import(string name, byte[] content, string? contentHash = null)
        {
            _file = (name, content);
            return Service().ImportUilmFileWithResultAsync(new UilmImportEvent { FileId = "f1", ProjectKey = _tenantId, MessageCoRelationId = "c1", ContentHash = contentHash });
        }

        private async Task<BlocksLanguageKey> Stored(string keyName) => await Keys.Find(k => k.KeyName == keyName).SingleAsync().ConfigureAwait(false);

        private const string _example1 = "[{\"Module\":\"web\",\"KeyName\":\"btn.save\",\"Resources\":[{\"Culture\":\"de-DE\",\"Value\":\"Sichern\"},{\"Culture\":\"it-IT\",\"Value\":\"Salva\"}]}," +
                                        "{\"Module\":\"app\",\"KeyName\":\"title\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"Home\"}]}," +
                                        "{\"Module\":\"web\",\"KeyName\":\" \",\"Resources\":[]}]";

        [Fact]
        public async Task Example5_H8_H11_a_direct_import_writes_the_file_and_reports_its_counts()
        {
            var result = await Import("keys.json", _example1);

            result.Should().BeEquivalentTo(new UilmImportResult { Created = 1, Updated = 1, Unchanged = 0, Skipped = 1, NewModules = 1, SkippedLanguages = _italianOnly, ErrorCode = null });

            var save = await Stored("btn.save");
            save.Resources.Select(r => (r.Culture, r.Value)).Should().BeEquivalentTo(new[] { ("en-US", "Save"), ("de-DE", "Sichern") });
            save.IsPartiallyTranslated.Should().BeTrue("the file does not carry the flag");
            var title = await Stored("title");
            title.Resources.Select(r => (r.Culture, r.Value)).Should().Equal(("en-US", "Home"));
            (await Modules.Find(m => m.ModuleName == "app").SingleAsync()).ItemId.Should().Be(title.ModuleId);
            (await Keys.CountDocumentsAsync(k => k.KeyName == " ")).Should().Be(0, "a blocked row is never written");
            (await Keys.Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync()).SelectMany(k => k.Resources).Should().NotContain(r => r.Culture == "it-IT");

            _timeline.Select(t => t.LogFrom).Should().BeEquivalentTo(_importEntries);
            _timeline.Select(t => t.OperationId).Distinct().Should().ContainSingle();
        }

        [Fact]
        public async Task Example2_H6_an_xlsx_import_merges_instead_of_erasing_empty_cells()
        {
            var bytes = UilmImportFixtures.Xlsx(new List<FixtureRow> { new("m1", "web", "btn.save", new Dictionary<string, string?> { ["en-US"] = "Save", ["de-DE"] = "" }) }, _languages);

            var result = await Import("keys.xlsx", bytes);

            result.Should().BeEquivalentTo(new { Created = 0, Updated = 0, Unchanged = 1, ErrorCode = (string?)null });
            var stored = await Stored("btn.save");
            stored.Resources.Select(r => (r.Culture, r.Value, r.CharacterLength))
                .Should().BeEquivalentTo(new[] { ("en-US", "Save", 4), ("de-DE", "Speichern", 9) });
            stored.LastUpdateDate.Should().Be(new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc), "#304 R2: an unchanged key is not written");
            _timeline.Should().ContainSingle().Which.LogFrom.Should().Be("UilmImport.NoChange", "#304 R3: an import that wrote no key leaves one no-change row");
        }

        [Fact]
        public async Task H6_a_csv_import_overwrites_only_non_empty_values_and_keeps_absent_languages()
        {
            var result = await Import("keys.csv", "ItemId,ModuleId,Module,KeyName,en-US\n,m1,web,btn.save,Store\n");

            result.Updated.Should().Be(1);
            (await Stored("btn.save")).Resources.Select(r => (r.Culture, r.Value)).Should().BeEquivalentTo(new[] { ("en-US", "Store"), ("de-DE", "Speichern") });
        }

        [Fact]
        public async Task C10_a_file_that_changed_after_the_review_fails_before_any_write()
        {
            var result = await Import("keys.json", _example1, contentHash: new string('0', 64));

            result.ErrorCode.Should().Be("FILE_CHANGED");
            (await Keys.CountDocumentsAsync(FilterDefinition<BlocksLanguageKey>.Empty)).Should().Be(1);
            (await Stored("btn.save")).Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("Speichern");
        }

        [Fact]
        public async Task C10_the_reviewed_hash_lets_the_import_run()
        {
            var result = await Import("keys.json", _example1, contentHash: UilmImportAnalyzer.Hash(Encoding.UTF8.GetBytes(_example1)));

            result.ErrorCode.Should().BeNull();
        }

        [Fact]
        public async Task C4_A3_limits_and_structure_errors_fail_the_direct_job_with_their_code_and_write_nothing()
        {
            (await Import("keys.json", "{ broken")).ErrorCode.Should().Be("INVALID_FILE");
            (await Import("keys.csv", "ItemId,Module,en-US\n,web,x\n")).ErrorCode.Should().Be("MISSING_COLUMNS");
            (await Import("keys.json", "[]")).ErrorCode.Should().Be("EMPTY_FILE");
            (await Import("keys.txt", "x")).ErrorCode.Should().Be("UNSUPPORTED_FILE_TYPE");
            (await Import("keys.json", UilmImportFixtures.Json(Enumerable.Range(0, UilmImportLimits.MaxKeyRows + 1).Select(i => new FixtureRow(null, "m", "k" + i, new Dictionary<string, string?>()))))).ErrorCode.Should().Be("TOO_MANY_KEYS");
            (await Import("keys.json", new byte[UilmImportLimits.MaxFileBytes + 1])).ErrorCode.Should().Be("FILE_TOO_LARGE");

            (await Keys.CountDocumentsAsync(FilterDefinition<BlocksLanguageKey>.Empty)).Should().Be(1);
            (await Modules.CountDocumentsAsync(FilterDefinition<BlocksLanguageModule>.Empty)).Should().Be(1);
            _timeline.Should().BeEmpty();
        }

        [Fact]
        public async Task C15_a_failure_after_writing_started_is_partially_applied_and_recounts_the_touched_modules()
        {
            var failing = DispatchProxy.Create<IKeyRepository, FailingKeyInsertProxy>();
            ((FailingKeyInsertProxy)(object)failing).Target = _repository;
            _file = ("keys.json", Encoding.UTF8.GetBytes(_example1));

            var result = await Service(failing).ImportUilmFileWithResultAsync(new UilmImportEvent { FileId = "f1", ProjectKey = _tenantId });

            result.ErrorCode.Should().Be("PARTIALLY_APPLIED");
            ((FailingKeyInsertProxy)(object)failing).Recounted.Should().NotBeEmpty();
        }

        [Fact]
        public async Task C9_a_direct_xlf_import_ends_with_xlf_review_required_and_writes_nothing()
        {
            const string xlf = "<?xml version=\"1.0\" encoding=\"utf-8\"?><xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">" +
                               "<file source-language=\"en-US\" target-language=\"en-GB\" original=\"web\"><body><trans-unit id=\"Hello\"><source>Hello</source><target>Hello there</target></trans-unit></body></file></xliff>";

            var result = await Import("messages.en-GB.xlf", xlf);

            result.ErrorCode.Should().Be("XLF_REVIEW_REQUIRED");
            (await Keys.CountDocumentsAsync(k => k.KeyName == "Hello")).Should().Be(0);
        }
    }

#pragma warning disable CA1812, CA1852 // created by DispatchProxy.Create
    /// <summary>Forwards to a real repository; inserting keys throws, and module recounts are recorded.</summary>
    internal class FailingKeyInsertProxy : DispatchProxy
    {
        public IKeyRepository Target { get; set; } = null!;
        public List<string> Recounted { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IKeyRepository.InsertOrMergeResourceKeysAsync))
            {
                throw new MongoException("connection lost while inserting keys");
            }
            if (targetMethod.Name == nameof(IKeyRepository.UpdateKeysCountOfAppsAsync))
            {
                Recounted.AddRange((IReadOnlyCollection<string>)args![0]!);
            }

            try
            {
                return targetMethod.Invoke(Target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw ex.InnerException;
            }
        }
    }
#pragma warning restore CA1812, CA1852
}
