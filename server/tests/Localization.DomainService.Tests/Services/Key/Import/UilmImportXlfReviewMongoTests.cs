using System.IO.Compression;
using System.Net;
using System.Text;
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
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using StorageDriver;
using Xunit;
using BlocksLanguage = Localization.DomainService.Repositories.BlocksLanguage;
using BlocksLanguageKey = Localization.DomainService.Repositories.BlocksLanguageKey;
using KeyModel = Localization.DomainService.Services.Key;
using KeyTimeline = Localization.DomainService.Services.KeyTimeline;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>
    /// #416 against real MongoDB (EphemeralMongo, or BLOCKS_TEST_MONGO_URI): the XLF preview checks (C1, C16), the review
    /// with its settings (H7, H16, C18), the analysis of an XLF file (H8–H10, H12, H13, C7, C8), the apply checks (C10,
    /// C20), the worker write from the stored rows (H11) and the export round trip (H14). English codes only: the project
    /// has <c>en-US</c> (default) and <c>en-GB</c>; Storage is stubbed.
    /// </summary>
    public sealed class UilmImportXlfReviewMongoTests : IDisposable
    {
        private const string _user = "user-416";
        private const string _projectKey = "project-416";
        private static readonly DateTime _stored = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);

        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_i416_" + Guid.NewGuid().ToString("N");
        private readonly string _tenantId = "i416-tenant-" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly Mock<IStorageDriverService> _storage = new();
        private readonly Mock<ILanguageManagementService> _languages = new();
        private readonly Mock<IKeyManagementService> _keyManagement = new();
        private readonly Mock<IKeyTimelineRepository> _timelineRepository = new();
        private readonly List<KeyTimeline> _timeline = new();
        private readonly ImportTestClock _clock = new();
        private readonly List<UilmImportRequest> _queued = new();
        private readonly List<UilmImportAnalysisEvent> _analyses = new();
        private readonly Dictionary<string, (string Name, byte[] Content)> _files = new();
        private readonly KeyRepository _keyRepository;
        private readonly UilmImportReviewRepository _reviewRepository;
        private readonly UilmImportReviewService _service;
        private readonly UilmImportAnalysisService _analysis;

        public UilmImportXlfReviewMongoTests()
        {
            TestBlocksContext.Set(_tenantId, _user);
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_database);
            _keyRepository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);
            _reviewRepository = new UilmImportReviewRepository(_provider.Object, _clock);

            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(() => new List<Language>
            {
                new() { LanguageCode = "en-US", LanguageName = "English (US)", IsDefault = true },
                new() { LanguageCode = "en-GB", LanguageName = "English (GB)" },
            });
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync((GetFileRequest r) => _files.TryGetValue(r.FileId, out var f)
                    ? new FileResponse { ItemId = r.FileId, Name = f.Name, Url = "https://storage.test/" + r.FileId, SizeInBytes = f.Content.LongLength }
                    : null);
            _keyManagement.Setup(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>()))
                .Callback<UilmImportRequest>(r => { lock (_queued) _queued.Add(r); })
                .Returns(Task.CompletedTask);
            _keyManagement.Setup(k => k.SendUilmImportAnalysisEvent(It.IsAny<UilmImportAnalysisEvent>()))
                .Callback<UilmImportAnalysisEvent>(e => { lock (_analyses) _analyses.Add(e); })
                .Returns(Task.CompletedTask);
            _timelineRepository.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>()))
                .Callback<List<KeyTimeline>, string>((rows, _) => _timeline.AddRange(rows))
                .Returns(Task.CompletedTask);
            _timelineRepository.Setup(t => t.SaveKeyTimelineAsync(It.IsAny<KeyTimeline>())).Callback<KeyTimeline>(_timeline.Add).Returns(Task.CompletedTask);

            var notifications = new Mock<INotificationService>();
            notifications.Setup(n => n.NotifyImportReviewEvent(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string?>())).ReturnsAsync(true);
            _service = new UilmImportReviewService(_keyRepository, _languages.Object, _reviewRepository, new UilmImportFileAccess(_storage.Object, Http()),
                _keyManagement.Object, NullLogger<UilmImportReviewService>.Instance, _clock);
            _analysis = new UilmImportAnalysisService(_reviewRepository, _keyRepository, _languages.Object, new UilmImportFileAccess(_storage.Object, Http()),
                notifications.Object, NullLogger<UilmImportAnalysisService>.Instance, _clock);

            Modules.InsertOne(new BlocksLanguageModule { ItemId = "m1", ModuleName = "web" });
            Keys.InsertOne(new BlocksLanguageKey
            {
                ItemId = "k1", ModuleId = "m1", KeyName = "Sidenav.Membership", Value = string.Empty,
                Resources = new[] { new Resource { Culture = "en-US", Value = "Membership" }, new Resource { Culture = "en-GB", Value = "Membership (GB)" } },
                CreateDate = _stored, LastUpdateDate = _stored,
            });
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private IMongoCollection<BlocksLanguageModule> Modules => _database.GetCollection<BlocksLanguageModule>("BlocksLanguageModules");
        private IMongoCollection<BlocksLanguageKey> Keys => _database.GetCollection<BlocksLanguageKey>("BlocksLanguageKeys");
        private IMongoCollection<BsonDocument> Reviews => _database.GetCollection<BsonDocument>(UilmImportReviewRepository.ReviewsCollection);

        private sealed class FileHandler : HttpMessageHandler
        {
            private readonly UilmImportXlfReviewMongoTests _owner;
            public FileHandler(UilmImportXlfReviewMongoTests owner) => _owner = owner;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_owner._files[request.RequestUri!.AbsolutePath.TrimStart('/')].Content) });
        }

        private IHttpClientFactory Http()
        {
            var http = new Mock<IHttpClientFactory>();
            http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new FileHandler(this)));
            return http.Object;
        }

        private KeyManagementService Worker()
        {
            var provider = new Mock<IServiceProvider>();
            provider.Setup(p => p.GetService(typeof(IHttpClientFactory))).Returns(Http());
            provider.Setup(p => p.GetService(typeof(IUilmImportReviewRepository))).Returns(_reviewRepository);
            return new KeyManagementService(_keyRepository, _timelineRepository.Object, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object, NullLogger<KeyManagementService>.Instance, _languages.Object,
                new Mock<IModuleManagementService>().Object, new Mock<IMessageClient>().Object, new Mock<IAssistantService>().Object,
                _storage.Object, new StorageHelper(NullLogger<StorageHelper>.Instance, _storage.Object), provider.Object,
                new Mock<INotificationService>().Object, new Mock<IGlossaryRepository>().Object);
        }

        private void Upload(string fileId, string name, string content) => _files[fileId] = (name, Encoding.UTF8.GetBytes(content));

        /// <summary>Messages.xlf of spec example 1: an existing key, a key with an interpolation, a plain one, a repeat and a blank id.</summary>
        private static readonly string _base = UilmImportXlfParserTests.Xliff(
            "<trans-unit id=\"Sidenav.Membership\"><source>Membership</source></trans-unit>" +
            "<trans-unit id=\"Hello\"><source>Hello <x id=\"INTERPOLATION\"/></source></trans-unit>" +
            "<trans-unit id=\"Yes\"><source>Yes</source></trans-unit>" +
            "<trans-unit id=\"Yes\"><source>Yes</source></trans-unit>" +
            "<trans-unit id=\"\"><source>No id</source></trans-unit>");

        private static UilmImportPreviewRequest Xlf(string fileId = "f1", string? language = "en-US", string? moduleId = "m1", string? newModuleName = null) => new()
        {
            FileId = fileId, XlfLanguage = language, XlfModuleId = moduleId, XlfNewModuleName = newModuleName,
        };

        private async Task<UilmImportReviewResponse> Analysed(UilmImportPreviewRequest request)
        {
            var started = await _service.PreviewAsync(request);
            started.StatusCode.Should().Be(200, string.Join(",", started.Response.Errors?.Values ?? Array.Empty<string>()));
            await _analysis.AnalyseAsync(_analyses.Last(e => e.ReviewId == started.Response.ReviewId));
            var status = await _service.GetReviewAsync(new UilmImportReviewIdRequest { ReviewId = started.Response.ReviewId });
            status.StatusCode.Should().Be(200);
            return status.Response;
        }

        private async Task<UilmImportReviewResponse> Ready(UilmImportPreviewRequest request)
        {
            var review = await Analysed(request);
            review.Status.Should().Be(UilmImportReviewStatus.Ready, review.ErrorCode);
            return review;
        }

        private static UilmImportRequest Apply(UilmImportReviewResponse review, string? fingerprint = null) => new()
        {
            FileId = review.FileId!, MessageCoRelationId = "c1", ReviewId = review.ReviewId, ContentHash = review.ContentHash,
            ReviewFingerprint = fingerprint ?? review.ReviewFingerprint,
        };

        private async Task<UilmImportResult> ApplyAndWrite(UilmImportReviewResponse review)
        {
            var applied = await _service.ApplyAsync(Apply(review));
            applied.StatusCode.Should().Be(200, string.Join(",", applied.Response.Errors?.Values ?? Array.Empty<string>()));
            return await Worker().ImportUilmFileWithResultAsync(new UilmImportEvent
            {
                FileId = review.FileId!, ProjectKey = _projectKey, MessageCoRelationId = "c1", ContentHash = review.ContentHash, ReviewId = review.ReviewId,
            });
        }

        private async Task<BlocksLanguageKey> Stored(string keyName) => await Keys.Find(k => k.KeyName == keyName).SingleAsync();

        private static string? Value(BlocksLanguageKey key, string culture) => key.Resources?.SingleOrDefault(r => r.Culture == culture)?.Value;

        // ---------------------------------------------------------------- preview (§6.1)

        public static TheoryData<string?, string?, string?, string, string> PreviewRefusals() => new()
        {
            { null, "m1", null, "XlfLanguage", "XLF_LANGUAGE_REQUIRED" },
            { "  ", "m1", null, "XlfLanguage", "XLF_LANGUAGE_REQUIRED" },
            { "en-AU", "m1", null, "XlfLanguage", "XLF_LANGUAGE_UNKNOWN" },
            { "en-GB", null, null, "XlfModule", "XLF_MODULE_REQUIRED" },
            { "en-GB", "missing", null, "XlfModule", "XLF_MODULE_NOT_FOUND" },
            { "en-GB", "m1", "web", "XlfModule", "INVALID_REQUEST" },
            { "en-GB", null, "   ", "XlfModule", "INVALID_REQUEST" },
            { "en-GB", null, new string('n', 51), "XlfModule", "INVALID_REQUEST" },
        };

        [Theory]
        [MemberData(nameof(PreviewRefusals))]
        public async Task C1_an_xlf_preview_with_wrong_settings_is_refused_and_creates_no_review(string? language, string? moduleId, string? newModuleName, string field, string code)
        {
            Upload("f1", "messages.en-GB.xlf", _base);

            var outcome = await _service.PreviewAsync(Xlf(language: language, moduleId: moduleId, newModuleName: newModuleName));

            outcome.StatusCode.Should().Be(400);
            outcome.Response.Errors.Should().Equal(new Dictionary<string, string> { [field] = code });
            (await Reviews.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
            _analyses.Should().BeEmpty();
        }

        [Fact]
        public async Task C1_a_module_in_another_tenants_project_is_not_found()
        {
            Upload("f1", "messages.xlf", _base);
            TestBlocksContext.Set("other-tenant-" + Guid.NewGuid().ToString("N"), _user);
            var otherDatabase = _client.GetDatabase(_databaseName + "_other");
            _provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(otherDatabase);
            try
            {
                var outcome = await _service.PreviewAsync(Xlf());

                outcome.Response.Errors.Should().Equal(new Dictionary<string, string> { ["XlfModule"] = "XLF_MODULE_NOT_FOUND" });
            }
            finally
            {
                await _client.DropDatabaseAsync(_databaseName + "_other");
            }
        }

        [Fact]
        public async Task C16_the_xlf_fields_are_ignored_for_a_json_file()
        {
            Upload("f1", "keys.json", "[{\"Module\":\"web\",\"KeyName\":\"Yes\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"Yes\"}]}]");

            var review = await Ready(Xlf(language: "nope", moduleId: "missing"));

            review.Format.Should().Be("json");
            (review.XlfLanguage, review.XlfModuleId, review.XlfNewModuleName).Should().Be((null, null, null));
            _analyses.Single().XlfLanguage.Should().BeNull();
            (await Reviews.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync()).Contains("XlfLanguage").Should().BeFalse();
        }

        // ---------------------------------------------------------------- review and analysis (§6.2, §6.3)

        [Fact]
        public async Task H7_H8_an_xlf_review_is_analysed_by_unit_id_into_the_chosen_module()
        {
            Upload("f1", "messages.xlf", _base);

            var started = await _service.PreviewAsync(Xlf(language: "EN-us"));
            started.Response.Status.Should().Be(UilmImportReviewStatus.Analysing);
            (started.Response.Format, started.Response.XlfLanguage, started.Response.XlfModuleId).Should().Be(("xlf", "en-US", "m1"));
            _analyses.Single().Should().BeEquivalentTo(new { XlfLanguage = "en-US", XlfModuleId = "m1", XlfNewModuleName = (string?)null });

            await _analysis.AnalyseAsync(_analyses.Single());
            var review = (await _service.GetReviewAsync(new UilmImportReviewIdRequest { ReviewId = started.Response.ReviewId })).Response;

            review.Status.Should().Be(UilmImportReviewStatus.Ready, review.ErrorCode);
            review.Format.Should().Be("xlf");
            review.Summary.Should().BeEquivalentTo(new UilmImportReviewSummary { TotalKeys = 4, NewKeys = 2, ChangedKeys = 0, UnchangedKeys = 1, BlockedKeys = 1, NewModules = 0 });
            review.Modules.Should().ContainSingle().Which.Should().BeEquivalentTo(new { ModuleName = "web", ModuleId = "m1", IsNew = false });
            review.Warnings.Should().ContainSingle(w => w.Code == "duplicateKeysInFile");
            var rows = (await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = review.ReviewId, Page = 1, PageSize = 10 })).Response.Keys;
            rows.Select(r => (r.KeyName, r.Status, r.ReasonCode)).Should().Equal(
                ("Sidenav.Membership", "unchanged", null), ("Hello", "new", null), ("Yes", "new", null), ("", "blocked", "emptyKeyName"));
            rows[1].Changes.Single().Incoming.Should().Be("Hello <x id=\"INTERPOLATION\"/>");
        }

        [Fact]
        public async Task H9_H11_H12_a_translation_file_changes_the_other_language_and_the_worker_writes_it()
        {
            Upload("f1", "messages.en-GB.xlf", UilmImportXlfParserTests.Xliff(
                "<trans-unit id=\"Sidenav.Membership\"><source>Membership</source><target state=\"translated\">Memberships (GB)</target></trans-unit>" +
                "<trans-unit id=\"Hello\"><source>Hello <x id=\"INTERPOLATION\"/></source><target state=\"needs-translation\">Hi <x id=\"INTERPOLATION\"/></target></trans-unit>" +
                "<trans-unit id=\"Yes\"><source>Yes</source><target state=\"needs-translation\"/></trans-unit>"));

            var review = await Ready(Xlf(language: "en-GB"));
            review.Summary!.ChangedKeys.Should().Be(1);
            review.Summary.NewKeys.Should().Be(2);

            var result = await ApplyAndWrite(review);

            result.ErrorCode.Should().BeNull();
            var membership = await Stored("Sidenav.Membership");
            (Value(membership, "en-US"), Value(membership, "en-GB"), membership.IsPartiallyTranslated).Should().Be(("Membership", "Memberships (GB)", false));
            var hello = await Stored("Hello");
            (Value(hello, "en-US"), Value(hello, "en-GB"), hello.IsPartiallyTranslated).Should().Be(("Hello <x id=\"INTERPOLATION\"/>", "Hi <x id=\"INTERPOLATION\"/>", true));
            var yes = await Stored("Yes");
            (Value(yes, "en-US"), Value(yes, "en-GB")).Should().Be(("Yes", null));
            _timeline.Should().HaveCount(3);
        }

        [Fact]
        public async Task H13_a_new_module_is_shown_as_new_and_created_on_apply()
        {
            Upload("f1", "messages.xlf", _base);

            var review = await Ready(Xlf(moduleId: null, newModuleName: "  checkout  "));

            review.XlfNewModuleName.Should().Be("checkout");
            review.Modules.Should().ContainSingle(m => m.ModuleName == "checkout" && m.IsNew && m.BlockedKeys == 1);
            (await ApplyAndWrite(review)).ErrorCode.Should().BeNull();
            var created = await Modules.Find(m => m.ModuleName == "checkout").SingleAsync();
            (await Keys.CountDocumentsAsync(k => k.ModuleId == created.ItemId)).Should().Be(3);
        }

        [Fact]
        public async Task H13_a_new_module_name_equal_to_an_existing_one_uses_that_module()
        {
            Upload("f1", "messages.xlf", _base);

            var review = await Ready(Xlf(moduleId: null, newModuleName: " web "));

            review.Modules.Should().ContainSingle().Which.Should().BeEquivalentTo(new { ModuleName = "web", ModuleId = "m1", IsNew = false });
            review.Summary!.UnchangedKeys.Should().Be(1);
        }

        [Fact]
        public async Task C4_C18_a_failed_xlf_review_keeps_its_settings_and_its_reason()
        {
            Upload("f1", "keys.xlf", "<xliff version=\"2.0\" xmlns=\"urn:oasis:names:tc:xliff:document:2.0\"/>");

            var review = await Analysed(Xlf(language: "en-GB", moduleId: null, newModuleName: "checkout"));

            (review.Status, review.ErrorCode).Should().Be((UilmImportReviewStatus.Failed, "INVALID_FILE"));
            review.Problems!.Single().Message.Should().Be("Only XLIFF 1.2 files can be imported.");
            (review.Format, review.XlfLanguage, review.XlfModuleId, review.XlfNewModuleName).Should().Be(("xlf", "en-GB", null, "checkout"));
            var open = (await _service.GetOpenReviewAsync()).Response;
            (open.XlfLanguage, open.XlfNewModuleName).Should().Be(("en-GB", "checkout"));
        }

        [Fact]
        public async Task H16_a_reopened_xlf_review_answers_its_file_name_language_and_module()
        {
            Upload("f1", "messages.en-GB.xlf", _base);
            await Ready(Xlf(language: "en-GB"));

            var open = (await _service.GetOpenReviewAsync()).Response;

            (open.FileName, open.Format, open.XlfLanguage, open.XlfModuleId).Should().Be(("messages.en-GB.xlf", "xlf", "en-GB", "m1"));
        }

        // ---------------------------------------------------------------- apply (§6.2, §6.7)

        [Fact]
        public async Task C10_a_replayed_apply_with_another_languages_fingerprint_is_refused_and_writes_nothing()
        {
            Upload("f1", "messages.xlf", _base);
            var asDefault = await Ready(Xlf(language: "en-US"));
            var asOther = await Ready(Xlf(language: "en-GB"));
            asDefault.ReviewFingerprint.Should().NotBe(asOther.ReviewFingerprint);

            var outcome = await _service.ApplyAsync(Apply(asOther, asDefault.ReviewFingerprint));

            outcome.StatusCode.Should().Be(400);
            outcome.Response.Errors.Should().Equal(new Dictionary<string, string> { ["ReviewId"] = "REVIEW_MISMATCH" });
            _queued.Should().BeEmpty();
        }

        [Fact]
        public async Task C10_a_stored_review_whose_settings_were_changed_no_longer_matches_its_fingerprint()
        {
            Upload("f1", "messages.xlf", _base);
            var review = await Ready(Xlf());
            await Reviews.UpdateOneAsync(new BsonDocument("_id", review.ReviewId), Builders<BsonDocument>.Update.Set("XlfLanguage", "en-GB"));

            var outcome = await _service.ApplyAsync(Apply(review));

            outcome.StatusCode.Should().Be(409);
            outcome.Response.Errors.Should().Equal(new Dictionary<string, string> { ["ReviewId"] = "KEYS_CHANGED_AFTER_REVIEW" });
            _queued.Should().BeEmpty();
        }

        [Fact]
        public async Task C11_keys_changed_after_an_xlf_review_refuse_the_apply()
        {
            Upload("f1", "messages.xlf", _base);
            var review = await Ready(Xlf());
            await Keys.UpdateOneAsync(k => k.ItemId == "k1", Builders<BlocksLanguageKey>.Update.Set(k => k.LastUpdateDate, _stored.AddDays(1)));

            var outcome = await _service.ApplyAsync(Apply(review));

            outcome.Response.Errors.Should().Equal(new Dictionary<string, string> { ["ReviewId"] = "KEYS_CHANGED_AFTER_REVIEW" });
        }

        [Fact]
        public async Task C9_the_direct_import_of_an_xlf_is_refused_before_anything_is_queued()
        {
            Upload("f1", "messages.XLF", _base);
            Upload("f2", "keys.json", "[]");

            var refused = await _service.RefuseDirectImportAsync("f1");

            refused!.StatusCode.Should().Be(400);
            refused.Response.Errors.Should().Equal(new Dictionary<string, string> { ["FileId"] = "XLF_REVIEW_REQUIRED" });
            refused.Response.Message.Should().Be("XLF files must be imported through the import review. Start with Key/UilmImportPreview.");
            (await _service.RefuseDirectImportAsync("f2")).Should().BeNull();
            (await _service.RefuseDirectImportAsync("missing")).Should().BeNull("a missing file is reported by the worker, as before");
        }

        // ---------------------------------------------------------------- round trip (H14)

        [Fact]
        public async Task H14_an_xlf_export_imported_back_into_its_module_is_all_unchanged_and_writes_nothing()
        {
            Upload("seed", "messages.en-GB.xlf", UilmImportXlfParserTests.Xliff(
                "<trans-unit id=\"Hello\"><source>Hello <x id=\"INTERPOLATION\"/> &amp; welcome</source><target state=\"needs-translation\">Hi <x id=\"INTERPOLATION\"/></target></trans-unit>" +
                "<trans-unit id=\"Terms\"><source>Terms &amp; Conditions &lt;b&gt;</source><target state=\"final\">Terms (GB)</target></trans-unit>" +
                "<trans-unit id=\"OnlyDefault\"><source>Only default</source></trans-unit>"));
            (await ApplyAndWrite(await Ready(Xlf("seed", language: "en-GB")))).ErrorCode.Should().BeNull();

            var keys = await Keys.Find(k => k.ModuleId == "m1").ToListAsync();
            var languages = new List<BlocksLanguage> { new() { LanguageCode = "en-US" }, new() { LanguageCode = "en-GB" } };
            var zip = await new XlfOutputGeneratorService(NullLogger<XlfOutputGeneratorService>.Instance)
                .GenerateAsync<MemoryStream>(languages, await Modules.Find(_ => true).ToListAsync(), keys, "en-US");
            using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
            foreach (var entry in archive.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                Upload(entry.Name, entry.Name, await reader.ReadToEndAsync());
            }
            archive.Entries.Select(e => e.Name).Should().BeEquivalentTo("messages.en-US.xlf", "messages.en-GB.xlf");

            foreach (var (file, language) in new[] { ("messages.en-GB.xlf", "en-GB"), ("messages.en-US.xlf", "en-US") })
            {
                var review = await Ready(Xlf(file, language: language));

                review.Summary.Should().BeEquivalentTo(new UilmImportReviewSummary { TotalKeys = 4, UnchangedKeys = 4 }, file);
                (await _service.ApplyAsync(Apply(review))).Response.Errors.Should().Equal(new Dictionary<string, string> { ["ReviewId"] = "NOTHING_TO_IMPORT" });
            }
        }
    }
}
