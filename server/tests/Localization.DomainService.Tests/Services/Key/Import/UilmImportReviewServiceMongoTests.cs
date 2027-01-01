using System.Net;
using System.Text;
using Blocks.Genesis;
using DomainService.Storage;
using FluentAssertions;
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
using BlocksLanguageKey = Localization.DomainService.Repositories.BlocksLanguageKey;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>
    /// SPEC20 §6.2–§6.6 and #305 §6.2–§6.6 against real MongoDB (EphemeralMongo, or BLOCKS_TEST_MONGO_URI): the review
    /// started at once and analysed in the background (the analysis service run by hand, as the worker's consumer runs it),
    /// its status, open review, cancel and pages, and the apply checked without the file, with the real key and review
    /// repositories and a hand-moved clock. Storage is stubbed.
    /// </summary>
    public sealed partial class UilmImportReviewServiceMongoTests : IDisposable
    {
        private const string _user = "user-1";
        private static readonly int[] _oneAppliedOneRefused = { 200, 409 };
        private static readonly string[] _lookupIndexes = { "ReviewId_RowIndex", "ReviewId_Status_RowIndex", "ReviewId_ModuleName_RowIndex" };
        private const string _example1 = "[{\"Module\":\"web\",\"KeyName\":\"btn.save\",\"Resources\":[{\"Culture\":\"de-DE\",\"Value\":\"Sichern\"},{\"Culture\":\"it-IT\",\"Value\":\"Salva\"}]}," +
                                        "{\"Module\":\"app\",\"KeyName\":\"title\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"Home\"}]}," +
                                        "{\"Module\":\"web\",\"KeyName\":\" \",\"Resources\":[]}]";

        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec20_" + Guid.NewGuid().ToString("N");
        private readonly string _tenantId = "spec20-tenant-" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly Mock<IStorageDriverService> _storage = new();
        private readonly Mock<ILanguageManagementService> _languages = new();
        private readonly Mock<IKeyManagementService> _keyManagement = new();
        private readonly Mock<INotificationService> _notifications = new();
        private readonly ImportTestClock _clock = new();
        private readonly List<UilmImportRequest> _queued = new();
        private readonly List<UilmImportAnalysisEvent> _analyses = new();
        private readonly Dictionary<string, (string Name, byte[] Content, HttpStatusCode Status, long Size)> _files = new();
        private readonly KeyRepository _keyRepository;
        private readonly UilmImportReviewRepository _reviewRepository;
        private readonly UilmImportReviewService _service;
        private readonly UilmImportAnalysisService _analysis;
        private int _downloads;

        public UilmImportReviewServiceMongoTests()
        {
            TestBlocksContext.Set(_tenantId, _user);
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_database);
            _keyRepository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);
            _reviewRepository = new UilmImportReviewRepository(_provider.Object, _clock);

            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(() => _projectLanguages.Select(c => new Language { LanguageCode = c, LanguageName = c }).ToList());
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync((GetFileRequest r) => _files.TryGetValue(r.FileId, out var f)
                    ? new FileResponse { ItemId = r.FileId, Name = f.Name, Url = "https://storage.test/" + r.FileId, SizeInBytes = f.Size }
                    : null);
            _keyManagement.Setup(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>()))
                .Callback<UilmImportRequest>(r => { lock (_queued) _queued.Add(r); })
                .Returns(Task.CompletedTask);
            _keyManagement.Setup(k => k.SendUilmImportAnalysisEvent(It.IsAny<UilmImportAnalysisEvent>()))
                .Callback<UilmImportAnalysisEvent>(e => { lock (_analyses) _analyses.Add(e); })
                .Returns(Task.CompletedTask);
            _notifications.Setup(n => n.NotifyImportReviewEvent(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string?>()))
                .ReturnsAsync(true);

            var http = new Mock<IHttpClientFactory>();
            http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new FileHandler(this)));

            _service = new UilmImportReviewService(_keyRepository, _languages.Object, _reviewRepository, new UilmImportFileAccess(_storage.Object, http.Object),
                _keyManagement.Object, NullLogger<UilmImportReviewService>.Instance, _clock);
            _analysis = new UilmImportAnalysisService(_reviewRepository, _keyRepository, _languages.Object, new UilmImportFileAccess(_storage.Object, http.Object),
                _notifications.Object, NullLogger<UilmImportAnalysisService>.Instance, _clock);

            Modules.InsertOne(new BlocksLanguageModule { ItemId = "m1", ModuleName = "web" });
            Keys.InsertOne(new BlocksLanguageKey
            {
                ItemId = "k1", ModuleId = "m1", KeyName = "btn.save", Value = string.Empty,
                Resources = new[] { new Resource { Culture = "en-US", Value = "Save" }, new Resource { Culture = "de-DE", Value = "Speichern" } },
                LastUpdateDate = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc),
            });
        }

        private List<string> _projectLanguages = new() { "en-US", "de-DE" };

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private IMongoCollection<BlocksLanguageModule> Modules => _database.GetCollection<BlocksLanguageModule>("BlocksLanguageModules");
        private IMongoCollection<BlocksLanguageKey> Keys => _database.GetCollection<BlocksLanguageKey>("BlocksLanguageKeys");
        private IMongoCollection<BsonDocument> Reviews => _database.GetCollection<BsonDocument>(UilmImportReviewRepository.ReviewsCollection);
        private IMongoCollection<BsonDocument> ReviewRows => _database.GetCollection<BsonDocument>(UilmImportReviewRepository.RowsCollection);

        private sealed class FileHandler : HttpMessageHandler
        {
            private readonly UilmImportReviewServiceMongoTests _owner;
            public FileHandler(UilmImportReviewServiceMongoTests owner) => _owner = owner;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _owner._downloads);
                var file = _owner._files[request.RequestUri!.AbsolutePath.TrimStart('/')];
                return Task.FromResult(new HttpResponseMessage(file.Status) { Content = new ByteArrayContent(file.Content) });
            }
        }

        private void Upload(string fileId, string name, byte[] content, HttpStatusCode status = HttpStatusCode.OK, long? size = null) =>
            _files[fileId] = (name, content, status, size ?? content.LongLength);

        private void Upload(string fileId, string name, string content) => Upload(fileId, name, Encoding.UTF8.GetBytes(content));

        /// <summary>Starts a review: answered at once, analysing, with its analysis queued.</summary>
        private async Task<UilmImportReviewResponse> Start(string fileId = "f1")
        {
            var outcome = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = fileId }).ConfigureAwait(false);
            outcome.StatusCode.Should().Be(200, string.Join(",", outcome.Response.Errors?.Values ?? Array.Empty<string>()));
            outcome.Response.Status.Should().Be(UilmImportReviewStatus.Analysing);
            return outcome.Response;
        }

        /// <summary>Runs the queued analysis of a review, as the worker's consumer does.</summary>
        private Task Analyse(string reviewId) => _analysis.AnalyseAsync(_analyses.Last(e => e.ReviewId == reviewId));

        private async Task<UilmImportMutationOutcome<UilmImportReviewResponse>> Status(string reviewId) =>
            await _service.GetReviewAsync(new UilmImportReviewIdRequest { ReviewId = reviewId }).ConfigureAwait(false);

        /// <summary>Starts a review, analyses it and answers its status (ready or failed).</summary>
        private async Task<UilmImportReviewResponse> Analysed(string fileId = "f1")
        {
            var started = await Start(fileId).ConfigureAwait(false);
            await Analyse(started.ReviewId!).ConfigureAwait(false);
            var status = await Status(started.ReviewId!).ConfigureAwait(false);
            status.StatusCode.Should().Be(200);
            return status.Response;
        }

        /// <summary>A ready review of the file.</summary>
        private async Task<UilmImportReviewResponse> Preview(string fileId = "f1")
        {
            var review = await Analysed(fileId).ConfigureAwait(false);
            review.Status.Should().Be(UilmImportReviewStatus.Ready, review.ErrorCode);
            return review;
        }

        /// <summary>A failed review of the file: its code, with the review as answered.</summary>
        private async Task<UilmImportReviewResponse> Failed(string fileId, string code)
        {
            var review = await Analysed(fileId).ConfigureAwait(false);
            (review.Status, review.ErrorCode).Should().Be((UilmImportReviewStatus.Failed, code));
            review.Errors!["FileId"].Should().Be(code);
            (await ReviewRows.CountDocumentsAsync(new BsonDocument("ReviewId", review.ReviewId))).Should().Be(0, "a failed review keeps no rows");
            return review;
        }

        private static UilmImportRequest Apply(UilmImportReviewResponse review, string fileId = "f1") => new()
        {
            FileId = fileId,
            MessageCoRelationId = "c1",
            ReviewId = review.ReviewId,
            ContentHash = review.ContentHash,
            ReviewFingerprint = review.ReviewFingerprint,
        };

        private static string Code(BaseMutationResponse response) => response.Errors!.Where(e => e.Key != "Problems").Select(e => e.Value).Single();

        // ---------------------------------------------------------------- preview

        [Fact]
        public async Task H1_H3_the_preview_returns_the_review_stores_it_for_60_minutes_and_writes_no_key_or_module()
        {
            Upload("f1", "keys.json", _example1);
            var keysBefore = await Keys.Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync();

            var review = await Preview();

            review.IsSuccess.Should().BeTrue();
            review.Format.Should().Be("json");
            review.FileName.Should().Be("keys.json");
            review.ContentHash.Should().Be(UilmImportAnalyzer.Hash(Encoding.UTF8.GetBytes(_example1))).And.MatchRegex("^[0-9a-f]{64}$");
            review.ReviewFingerprint.Should().MatchRegex("^[0-9a-f]{64}$");
            review.Summary.Should().BeEquivalentTo(new UilmImportReviewSummary { TotalKeys = 3, NewKeys = 1, ChangedKeys = 1, UnchangedKeys = 0, BlockedKeys = 1, NewModules = 1 });
            review.Languages!.Unknown.Should().Equal("it-IT");
            review.Warnings.Should().ContainSingle(w => w.Code == "unknownLanguages");

            var stored = await Reviews.Find(new BsonDocument("_id", review.ReviewId)).SingleAsync();
            stored["CreatedBy"].AsString.Should().Be(_user);
            stored["Status"].AsString.Should().Be("ready");
            (stored["ExpiresAt"].ToUniversalTime() - stored["ReadyAt"].ToUniversalTime()).Should().Be(TimeSpan.FromMinutes(60));
            review.ExpiresAt.Should().BeCloseTo(_clock.Now.UtcDateTime.AddMinutes(60), TimeSpan.FromSeconds(1));
            (await ReviewRows.CountDocumentsAsync(new BsonDocument("ReviewId", review.ReviewId))).Should().Be(3);

            (await Modules.CountDocumentsAsync(FilterDefinition<BlocksLanguageModule>.Empty)).Should().Be(1);
            var keysAfter = await Keys.Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync();
            keysAfter.Should().BeEquivalentTo(keysBefore);
            _keyManagement.Verify(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>()), Times.Never);
            _notifications.Verify(n => n.NotifyImportReviewEvent(review.ReviewId!, "f1", _user, true, null), Times.Once);
        }

        [Fact]
        public async Task H1_the_preview_answers_analysing_at_once_without_reading_the_file_and_queues_its_analysis()
        {
            Upload("f1", "keys.json", _example1);

            var started = await Start();

            started.Should().BeEquivalentTo(new { IsSuccess = true, Status = "analysing", FileId = "f1", FileName = "keys.json" });
            started.Summary.Should().BeNull();
            _downloads.Should().Be(0, "the preview reads the file's metadata only");
            _analyses.Should().ContainSingle().Which.Should().BeEquivalentTo(new UilmImportAnalysisEvent
            {
                ReviewId = started.ReviewId!, FileId = "f1", ProjectKey = _tenantId, CreatedBy = _user,
            });
            var stored = await Reviews.Find(new BsonDocument("_id", started.ReviewId)).SingleAsync();
            stored["Status"].AsString.Should().Be("analysing");
            (stored["ExpiresAt"].ToUniversalTime() - stored["CreatedAt"].ToUniversalTime()).Should().Be(TimeSpan.FromMinutes(90));

            var status = await Status(started.ReviewId!);
            (status.StatusCode, status.Response.Status, status.Response.ContentHash).Should().Be((200, "analysing", null));
            var keys = await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = started.ReviewId });
            (keys.StatusCode, Code(keys.Response)).Should().Be((404, "REVIEW_NOT_FOUND"));
            var apply = await _service.ApplyAsync(new UilmImportRequest { FileId = "f1", ReviewId = started.ReviewId });
            (apply.StatusCode, Code(apply.Response)).Should().Be((400, "REVIEW_MISMATCH"));
            _notifications.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task A_preview_whose_analysis_cannot_be_queued_leaves_no_review()
        {
            Upload("f1", "keys.json", _example1);
            _keyManagement.Setup(k => k.SendUilmImportAnalysisEvent(It.IsAny<UilmImportAnalysisEvent>())).ThrowsAsync(new InvalidOperationException("bus down"));

            var preview = () => _service.PreviewAsync(new UilmImportPreviewRequest { FileId = "f1" });

            await preview.Should().ThrowAsync<InvalidOperationException>();
            (await Reviews.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("   ")]
        public async Task C2_a_blank_file_id_is_refused_without_reading_storage(string? fileId)
        {
            var outcome = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = fileId });
            (await _service.PreviewAsync(null)).StatusCode.Should().Be(400);
            var tooLong = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = new string('f', 129) });

            outcome.StatusCode.Should().Be(400);
            Code(outcome.Response).Should().Be("FILE_ID_REQUIRED");
            outcome.Response.Errors!.Keys.Should().Equal("FileId");
            Code(tooLong.Response).Should().Be("FILE_ID_REQUIRED");
            _storage.Verify(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()), Times.Never);
        }

        [Fact]
        public async Task C3_a_file_storage_does_not_have_for_this_tenant_is_404()
        {
            var outcome = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = "other-tenant-file" });

            outcome.StatusCode.Should().Be(404);
            Code(outcome.Response).Should().Be("FILE_NOT_FOUND");
        }

        [Fact]
        public async Task A_failed_download_fails_the_review_and_a_file_over_the_limit_is_413_at_once_without_downloading()
        {
            Upload("broken", "keys.json", Encoding.UTF8.GetBytes("gone"), HttpStatusCode.InternalServerError);
            Upload("big", "keys.json", Encoding.UTF8.GetBytes("[]"), size: UilmImportLimits.MaxFileBytes + 1);

            var broken = await Failed("broken", "FILE_DOWNLOAD_FAILED");
            var big = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = "big" });

            broken.Problems.Should().BeNull();
            (big.StatusCode, Code(big.Response)).Should().Be((413, "FILE_TOO_LARGE"));
            _downloads.Should().Be(1, "only the first file was downloaded, by its analysis");
            _notifications.Verify(n => n.NotifyImportReviewEvent(broken.ReviewId!, "broken", _user, false, "FILE_DOWNLOAD_FAILED"), Times.Once);
        }

        [Theory]
        [InlineData("notes.txt")]
        [InlineData("keys.xliff")] // #416: .xlf is a format now; XLIFF under another extension is not.
        public async Task C7_an_unsupported_file_is_refused_at_once_and_stores_no_review(string name)
        {
            Upload("f1", name, "{ broken");

            var outcome = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = "f1" });

            (outcome.StatusCode, Code(outcome.Response)).Should().Be((400, "UNSUPPORTED_FILE_TYPE"));
            (await Reviews.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
            _analyses.Should().BeEmpty();
        }

        [Fact]
        public async Task C2_a_malformed_file_fails_its_review_with_the_code_problems_and_failed_at()
        {
            Upload("f1", "keys.json", "{ broken");

            var review = await Failed("f1", "INVALID_FILE");

            review.Problems.Should().NotBeEmpty();
            var stored = await Reviews.Find(new BsonDocument("_id", review.ReviewId)).SingleAsync();
            stored["FailedAt"].ToUniversalTime().Should().BeCloseTo(_clock.Now.UtcDateTime, TimeSpan.FromSeconds(1));
            (stored["ExpiresAt"].ToUniversalTime() - stored["FailedAt"].ToUniversalTime()).Should().Be(TimeSpan.FromMinutes(60));
        }

        [Fact]
        public async Task Example4_and_6_limits_and_missing_columns_fail_the_review_with_problems_and_store_no_rows()
        {
            Upload("many", "big.json", UilmImportFixtures.Json(Enumerable.Range(0, UilmImportLimits.MaxKeyRows + 1).Select(i => new FixtureRow(null, "m", "k" + i, new Dictionary<string, string?>()))));
            Upload("cols", "keys.csv", "ItemId,ModuleId,Module,en-US\n,m1,web,Save\n");

            var many = await Failed("many", "TOO_MANY_KEYS");
            var cols = await Failed("cols", "MISSING_COLUMNS");

            cols.Problems.Should().ContainSingle().Which.Should().BeEquivalentTo(new UilmImportProblem { Row = 0, Message = "KeyName" });
            // The console's HTTP client keeps only `errors`, so the problems travel there too.
            cols.Errors!["Problems"].Should().Be("[{\"row\":0,\"message\":\"KeyName\"}]");
            many.Errors!.Should().NotContainKey("Problems");
            (await ReviewRows.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
        }

        // ---------------------------------------------------------------- review pages (H4, C8, C17)

        [Fact]
        public async Task H4_pages_are_sorted_by_row_and_filtered_by_status_module_and_a_literal_search()
        {
            var rows = Enumerable.Range(1, 7).Select(i => $"{{\"Module\":\"{(i % 2 == 0 ? "web" : "app")}\",\"KeyName\":\"Btn.{i}\",\"Resources\":[{{\"Culture\":\"en-US\",\"Value\":\"v{i}\"}}]}}");
            Upload("f1", "keys.json", "[" + string.Join(',', rows) + ",{\"Module\":\"web\",\"KeyName\":\"a.*b\",\"Resources\":[]}]");
            var review = await Preview();

            async Task<UilmImportReviewKeysResponse> Page(int page, int size, string? status = null, string? module = null, string? search = null)
            {
                var outcome = await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = review.ReviewId, Page = page, PageSize = size, Status = status, ModuleName = module, Search = search }).ConfigureAwait(false);
                outcome.StatusCode.Should().Be(200);
                return outcome.Response;
            }

            var first = await Page(1, 3);
            first.TotalCount.Should().Be(8);
            first.Keys.Select(k => k.RowIndex).Should().Equal(1, 2, 3);
            (await Page(3, 3)).Keys.Select(k => k.RowIndex).Should().Equal(7, 8);
            var past = await Page(9, 3);
            past.Keys.Should().BeEmpty();
            past.TotalCount.Should().Be(8);

            (await Page(1, 50, module: "web")).Keys.Select(k => k.KeyName).Should().Equal("Btn.2", "Btn.4", "Btn.6", "a.*b");
            (await Page(1, 50, status: "new", search: "BTN")).TotalCount.Should().Be(7);
            (await Page(1, 50, search: ".*")).Keys.Select(k => k.KeyName).Should().Equal("a.*b");
            (await Page(1, 50, search: "x.*")).TotalCount.Should().Be(0);
            (await Page(1, 1, status: "new")).Keys.Single().Changes.Should().ContainSingle().Which.Should().BeEquivalentTo(new UilmImportKeyChange { Culture = "en-US", Current = null, Incoming = "v1" });
        }

        [Fact]
        public async Task C8_a_review_of_another_user_or_an_unknown_one_is_404()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();

            TestBlocksContext.Set(_tenantId, "user-2");
            var other = await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = review.ReviewId });
            var unknown = await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = Guid.NewGuid().ToString() });
            var apply = await _service.ApplyAsync(Apply(review));

            (other.StatusCode, Code(other.Response)).Should().Be((404, "REVIEW_NOT_FOUND"));
            (unknown.StatusCode, Code(unknown.Response)).Should().Be((404, "REVIEW_NOT_FOUND"));
            (apply.StatusCode, Code(apply.Response)).Should().Be((400, "REVIEW_NOT_FOUND"));
        }

        [Fact]
        public async Task C8_an_expired_review_is_not_found_before_the_ttl_monitor_removes_it()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();
            await Reviews.UpdateOneAsync(new BsonDocument("_id", review.ReviewId), Builders<BsonDocument>.Update.Set("ExpiresAt", _clock.Now.UtcDateTime.AddSeconds(-1)));

            var outcome = await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = review.ReviewId });

            outcome.StatusCode.Should().Be(404);
        }

        [Fact]
        public async Task C17_invalid_page_requests_are_400_with_field_keyed_codes()
        {
            var outcome = await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest
            {
                ReviewId = "r", Page = 0, PageSize = 101, Status = "deleted", Search = new string('s', 201),
            });

            outcome.StatusCode.Should().Be(400);
            outcome.Response.Errors.Should().BeEquivalentTo(new Dictionary<string, string>
            {
                ["Page"] = "INVALID_REQUEST", ["PageSize"] = "INVALID_REQUEST", ["Status"] = "INVALID_REQUEST", ["Search"] = "INVALID_REQUEST",
            });
        }

        // ---------------------------------------------------------------- apply (H7, C9–C13)

        [Fact]
        public async Task H7_a_current_review_is_marked_applied_and_queued_once_with_its_id_and_hash()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();

            var outcome = await _service.ApplyAsync(Apply(review));

            outcome.StatusCode.Should().Be(200);
            outcome.Response.IsSuccess.Should().BeTrue();
            var queued = _queued.Should().ContainSingle().Subject;
            queued.Should().BeEquivalentTo(new { FileId = "f1", MessageCoRelationId = "c1", ReviewId = review.ReviewId, ContentHash = review.ContentHash });
            (await Reviews.Find(new BsonDocument("_id", review.ReviewId)).SingleAsync())["AppliedAt"].IsBsonNull.Should().BeFalse();
        }

        [Fact]
        public async Task C11_the_same_review_applied_twice_at_once_is_queued_once()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();

            var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => _service.ApplyAsync(Apply(review)))));
            var again = await _service.ApplyAsync(Apply(review));

            outcomes.Select(o => o.StatusCode).Should().BeEquivalentTo(_oneAppliedOneRefused);
            Code(outcomes.Single(o => o.StatusCode == 409).Response).Should().Be("REVIEW_ALREADY_APPLIED");
            (again.StatusCode, Code(again.Response)).Should().Be((409, "REVIEW_ALREADY_APPLIED"));
            _queued.Should().ContainSingle();
        }

        [Fact]
        public async Task C12_a_mismatched_file_hash_or_fingerprint_is_400_and_queues_nothing()
        {
            Upload("f1", "keys.json", _example1);
            Upload("f2", "keys.json", _example1);
            var review = await Preview();

            var file = await _service.ApplyAsync(Apply(review, "f2"));
            var hash = await _service.ApplyAsync(new UilmImportRequest { FileId = "f1", ReviewId = review.ReviewId, ContentHash = "x", ReviewFingerprint = review.ReviewFingerprint });
            var fingerprint = await _service.ApplyAsync(new UilmImportRequest { FileId = "f1", ReviewId = review.ReviewId, ContentHash = review.ContentHash, ReviewFingerprint = "y" });

            (file.StatusCode, Code(file.Response)).Should().Be((400, "REVIEW_FILE_MISMATCH"));
            (hash.StatusCode, Code(hash.Response)).Should().Be((400, "REVIEW_MISMATCH"));
            (fingerprint.StatusCode, Code(fingerprint.Response)).Should().Be((400, "REVIEW_MISMATCH"));
            _queued.Should().BeEmpty();
        }

        [Fact]
        public async Task H7_the_apply_check_reads_no_file_so_a_file_changed_after_the_review_does_not_matter()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();
            var downloads = _downloads;
            Upload("f1", "keys.json", _example1.Replace("Home", "Home!", StringComparison.Ordinal));

            var outcome = await _service.ApplyAsync(Apply(review));

            outcome.StatusCode.Should().Be(200);
            _downloads.Should().Be(downloads);
            _queued.Should().ContainSingle();
        }

        [Fact]
        public async Task Example3_C9_a_key_edited_after_the_review_is_409_and_nothing_is_queued()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();
            await Keys.UpdateOneAsync(k => k.ItemId == "k1", Builders<BlocksLanguageKey>.Update.Set(k => k.LastUpdateDate, DateTime.UtcNow));

            var outcome = await _service.ApplyAsync(Apply(review));

            outcome.StatusCode.Should().Be(409);
            outcome.Response.Errors.Should().BeEquivalentTo(new Dictionary<string, string> { ["ReviewId"] = "KEYS_CHANGED_AFTER_REVIEW" });
            _queued.Should().BeEmpty();
        }

        [Fact]
        public async Task C9_a_language_added_after_the_review_is_409_while_an_unrelated_key_edit_is_not()
        {
            Upload("f1", "keys.json", _example1);
            var first = await Preview();
            await Keys.InsertOneAsync(new BlocksLanguageKey { ItemId = "k9", ModuleId = "m1", KeyName = "unrelated", Value = string.Empty, Resources = Array.Empty<Resource>(), LastUpdateDate = DateTime.UtcNow });
            _projectLanguages.Add("fr-FR");

            var stale = await _service.ApplyAsync(Apply(first));
            _projectLanguages.Remove("fr-FR");
            var current = await _service.ApplyAsync(Apply(first));

            (stale.StatusCode, Code(stale.Response)).Should().Be((409, "KEYS_CHANGED_AFTER_REVIEW"));
            current.StatusCode.Should().Be(200, "the unrelated key is not part of the review");
        }

        [Fact]
        public async Task C13_a_review_without_new_or_changed_keys_is_nothing_to_import()
        {
            Upload("f1", "keys.csv", "ItemId,ModuleId,Module,KeyName,en-US,de-DE\n,m1,web,btn.save,Save,\n");
            var review = await Preview();
            review.Summary!.UnchangedKeys.Should().Be(1);

            var outcome = await _service.ApplyAsync(Apply(review));

            (outcome.StatusCode, Code(outcome.Response)).Should().Be((400, "NOTHING_TO_IMPORT"));
            _queued.Should().BeEmpty();
        }

        [Fact]
        public async Task Issue304_H4_a_length_only_change_is_listed_as_changed_with_equal_values_and_can_be_applied()
        {
            await Keys.UpdateOneAsync(k => k.ItemId == "k1", Builders<BlocksLanguageKey>.Update.Set(k => k.Resources,
                new[] { new Resource { Culture = "en-US", Value = "Save", CharacterLength = 10 } }));
            Upload("f1", "keys.csv", "ItemId,ModuleId,Module,KeyName,en-US,en-US_CharacterLength\n,m1,web,btn.save,Save,20\n");
            var review = await Preview();
            review.Summary!.ChangedKeys.Should().Be(1);

            var keys = await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = review.ReviewId, Page = 1, PageSize = 50, Status = "changed" });

            keys.Response.Keys.Single().Changes.Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new UilmImportKeyChange { Culture = "en-US", Current = "Save", Incoming = "Save" });
            (await _service.ApplyAsync(Apply(review))).StatusCode.Should().Be(200);
            _queued.Should().ContainSingle();
        }

        [Fact]
        public async Task Issue304_C3_the_same_length_is_still_nothing_to_import()
        {
            await Keys.UpdateOneAsync(k => k.ItemId == "k1", Builders<BlocksLanguageKey>.Update.Set(k => k.Resources,
                new[] { new Resource { Culture = "en-US", Value = "Save", CharacterLength = 10 } }));
            Upload("f1", "keys.csv", "ItemId,ModuleId,Module,KeyName,en-US,en-US_CharacterLength\n,m1,web,btn.save,Save,10\n");
            var review = await Preview();

            var outcome = await _service.ApplyAsync(Apply(review));

            (outcome.StatusCode, Code(outcome.Response)).Should().Be((400, "NOTHING_TO_IMPORT"));
            _queued.Should().BeEmpty();
        }

        // ---------------------------------------------------------------- lifecycle (#305 H2–H6, H14, C3–C5, C8, C18)

        [Fact]
        public async Task H4_the_open_review_is_the_callers_newest_analysing_ready_or_failed_one_never_an_applied_one()
        {
            Upload("f1", "keys.json", _example1);
            Upload("bad", "keys.json", "{ broken");

            (await _service.GetOpenReviewAsync()).StatusCode.Should().Be(404);
            var analysing = await Start();
            (await _service.GetOpenReviewAsync()).Response.Should().BeEquivalentTo(new { ReviewId = analysing.ReviewId, Status = "analysing" });

            await Analyse(analysing.ReviewId!);
            var ready = (await _service.GetOpenReviewAsync()).Response;
            (ready.ReviewId, ready.Status).Should().Be((analysing.ReviewId, "ready"));
            ready.Summary!.TotalKeys.Should().Be(3);

            TestBlocksContext.Set(_tenantId, "user-2");
            (await _service.GetOpenReviewAsync()).StatusCode.Should().Be(404, "reviews are per user");
            TestBlocksContext.Set(_tenantId, _user);

            (await _service.ApplyAsync(Apply(ready))).StatusCode.Should().Be(200);
            (await _service.GetOpenReviewAsync()).StatusCode.Should().Be(404, "an applied review is not open");
            (await Status(ready.ReviewId!)).StatusCode.Should().Be(404);

            var failed = await Failed("bad", "INVALID_FILE");
            var open = (await _service.GetOpenReviewAsync()).Response;
            open.Should().BeEquivalentTo(new { ReviewId = failed.ReviewId, Status = "failed", ErrorCode = "INVALID_FILE", FileId = "bad", FileName = "keys.json" });
            open.Problems.Should().NotBeEmpty();

            _clock.Advance(TimeSpan.FromMinutes(61));
            (await _service.GetOpenReviewAsync()).StatusCode.Should().Be(404, "a failed review is open for 60 minutes after it failed");
        }

        [Fact]
        public async Task H2_a_ready_review_is_kept_60_minutes_from_ready_then_not_found()
        {
            Upload("f1", "keys.json", _example1);
            var started = await Start();
            _clock.Advance(TimeSpan.FromMinutes(20));
            await Analyse(started.ReviewId!);

            _clock.Advance(TimeSpan.FromMinutes(59));
            (await Status(started.ReviewId!)).Response.Status.Should().Be("ready");
            _clock.Advance(TimeSpan.FromMinutes(2));
            (await Status(started.ReviewId!)).StatusCode.Should().Be(404);
            (await _service.GetOpenReviewAsync()).StatusCode.Should().Be(404);
        }

        [Fact]
        public async Task H6_D17_a_second_preview_replaces_the_callers_analysing_ready_and_failed_reviews_with_their_rows()
        {
            Upload("f1", "keys.json", _example1);
            Upload("bad", "keys.json", "{ broken");
            TestBlocksContext.Set(_tenantId, "user-2");
            var others = await Preview();
            TestBlocksContext.Set(_tenantId, _user);

            var ready = await Preview();
            var failed = await Failed("bad", "INVALID_FILE");
            (await Status(ready.ReviewId!)).StatusCode.Should().Be(404, "the failed review's preview replaced the ready one");
            (await ReviewRows.CountDocumentsAsync(new BsonDocument("ReviewId", ready.ReviewId))).Should().Be(0);

            var analysing = await Start();
            (await Status(failed.ReviewId!)).StatusCode.Should().Be(404);
            var latest = await Start();
            (await Status(analysing.ReviewId!)).StatusCode.Should().Be(404);

            // The replaced review's analysis finds nothing to do: no rows, no notification.
            await Analyse(analysing.ReviewId!);
            (await ReviewRows.CountDocumentsAsync(new BsonDocument("ReviewId", analysing.ReviewId))).Should().Be(0);
            _notifications.Verify(n => n.NotifyImportReviewEvent(analysing.ReviewId!, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string?>()), Times.Never);

            (await Reviews.CountDocumentsAsync(new BsonDocument("CreatedBy", _user))).Should().Be(1);
            (await Status(latest.ReviewId!)).Response.Status.Should().Be("analysing");
            TestBlocksContext.Set(_tenantId, "user-2");
            (await Status(others.ReviewId!)).Response.Status.Should().Be("ready", "another user's review is untouched");
        }

        [Fact]
        public async Task A3_of_two_racing_previews_the_later_one_survives()
        {
            Upload("f1", "keys.json", _example1);

            var started = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Start())));

            var survivors = await Reviews.Find(new BsonDocument("CreatedBy", _user)).ToListAsync();
            survivors.Should().ContainSingle();
            var latest = started.OrderBy(r => r.CreatedAt).ThenBy(r => r.ReviewId, StringComparer.Ordinal).Last();
            survivors[0]["_id"].AsString.Should().Be(latest.ReviewId);
        }

        [Fact]
        public async Task H5_cancel_deletes_the_review_and_its_rows_and_refuses_unknown_others_and_applied_ones()
        {
            Upload("f1", "keys.json", _example1);
            var ready = await Preview();

            (await _service.CancelReviewAsync(new UilmImportReviewIdRequest { ReviewId = " " })).StatusCode.Should().Be(400);
            (await _service.CancelReviewAsync(null)).StatusCode.Should().Be(400);
            TestBlocksContext.Set(_tenantId, "user-2");
            var other = await _service.CancelReviewAsync(new UilmImportReviewIdRequest { ReviewId = ready.ReviewId });
            (other.StatusCode, Code(other.Response)).Should().Be((404, "REVIEW_NOT_FOUND"));
            TestBlocksContext.Set(_tenantId, _user);

            (await _service.CancelReviewAsync(new UilmImportReviewIdRequest { ReviewId = ready.ReviewId })).StatusCode.Should().Be(200);
            (await Reviews.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
            (await ReviewRows.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
            var again = await _service.CancelReviewAsync(new UilmImportReviewIdRequest { ReviewId = ready.ReviewId });
            (again.StatusCode, Code(again.Response)).Should().Be((404, "REVIEW_NOT_FOUND"));

            var applied = await Preview();
            (await _service.ApplyAsync(Apply(applied))).StatusCode.Should().Be(200);
            var late = await _service.CancelReviewAsync(new UilmImportReviewIdRequest { ReviewId = applied.ReviewId });
            (late.StatusCode, Code(late.Response)).Should().Be((409, "REVIEW_ALREADY_APPLIED"));
        }

        [Fact]
        public async Task C5_a_review_cancelled_before_its_analysis_runs_gets_no_rows_and_no_notification()
        {
            Upload("f1", "keys.json", _example1);
            var started = await Start();
            (await _service.CancelReviewAsync(new UilmImportReviewIdRequest { ReviewId = started.ReviewId })).StatusCode.Should().Be(200);

            await Analyse(started.ReviewId!);

            (await ReviewRows.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
            _downloads.Should().Be(0);
            _notifications.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task C5_a_review_cancelled_while_it_is_analysed_removes_the_rows_already_written_and_is_not_notified()
        {
            Upload("f1", "keys.json", UilmImportFixtures.Json(Enumerable.Range(0, UilmImportLimits.ReviewRowInsertBatch * 2 + 5)
                .Select(i => new FixtureRow(null, "web", "k" + i, new Dictionary<string, string?> { ["en-US"] = "v" }))));
            var started = await Start();
            using var cancelAfterFirstBatch = new CancellationTokenSource();
            // The cancel lands after the first batch is written (the test watches the rows).
            var watcher = Task.Run(async () =>
            {
                while (!cancelAfterFirstBatch.IsCancellationRequested)
                {
                    if (await ReviewRows.CountDocumentsAsync(new BsonDocument("ReviewId", started.ReviewId)) > 0)
                    {
                        await _service.CancelReviewAsync(new UilmImportReviewIdRequest { ReviewId = started.ReviewId });
                        return;
                    }
                    await Task.Delay(1);
                }
            });
            await Analyse(started.ReviewId!);
            await cancelAfterFirstBatch.CancelAsync();
            await watcher;

            (await ReviewRows.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
            (await Reviews.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
            _notifications.Verify(n => n.NotifyImportReviewEvent(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), true, It.IsAny<string?>()), Times.AtMostOnce(),
                "when the cancel lands after the ready update the review was ready first; it is never notified after the cancel");
        }

        [Fact]
        public async Task C3_a_review_analysing_30_minutes_fails_as_timed_out_at_that_moment_and_its_late_analysis_writes_nothing()
        {
            Upload("f1", "keys.json", _example1);
            var started = await Start();
            var createdAt = (await Reviews.Find(new BsonDocument("_id", started.ReviewId)).SingleAsync())["CreatedAt"].ToUniversalTime();

            _clock.Advance(TimeSpan.FromMinutes(29));
            (await Status(started.ReviewId!)).Response.Status.Should().Be("analysing");
            _clock.Advance(TimeSpan.FromMinutes(2));
            var timedOut = (await _service.GetOpenReviewAsync()).Response;

            (timedOut.ReviewId, timedOut.Status, timedOut.ErrorCode).Should().Be((started.ReviewId, "failed", "ANALYSIS_TIMED_OUT"));
            var stored = await Reviews.Find(new BsonDocument("_id", started.ReviewId)).SingleAsync();
            stored["FailedAt"].ToUniversalTime().Should().Be(createdAt.AddMinutes(30));
            stored["ExpiresAt"].ToUniversalTime().Should().Be(createdAt.AddMinutes(90));

            await Analyse(started.ReviewId!);
            (await ReviewRows.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
            _notifications.VerifyNoOtherCalls();
            (await Status(started.ReviewId!)).Response.ErrorCode.Should().Be("ANALYSIS_TIMED_OUT");
        }

        [Fact]
        public async Task C3_an_analysis_that_passes_the_timeout_while_running_is_not_made_ready()
        {
            Upload("f1", "keys.json", _example1);
            var started = await Start();
            // The clock passes the timeout while the analysis reads the project's languages.
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(() =>
            {
                _clock.Advance(TimeSpan.FromMinutes(31));
                return _projectLanguages.Select(c => new Language { LanguageCode = c, LanguageName = c }).ToList();
            });

            await Analyse(started.ReviewId!);

            var stored = await Reviews.Find(new BsonDocument("_id", started.ReviewId)).SingleAsync();
            (stored["Status"].AsString, stored["ErrorCode"].AsString).Should().Be(("failed", "ANALYSIS_TIMED_OUT"));
            (await ReviewRows.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
            _notifications.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task C4_an_unexpected_failure_fails_the_review_with_import_failed_without_throwing()
        {
            Upload("f1", "keys.json", _example1);
            var started = await Start();
            _languages.Setup(l => l.GetLanguagesAsync()).ThrowsAsync(new TimeoutException("mongo"));

            await Analyse(started.ReviewId!);

            var review = (await Status(started.ReviewId!)).Response;
            (review.Status, review.ErrorCode).Should().Be(("failed", "IMPORT_FAILED"));
            _notifications.Verify(n => n.NotifyImportReviewEvent(started.ReviewId!, "f1", _user, false, "IMPORT_FAILED"), Times.Once);
        }

        [Fact]
        public async Task A_failed_notification_does_not_change_the_review()
        {
            Upload("f1", "keys.json", _example1);
            _notifications.Setup(n => n.NotifyImportReviewEvent(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string?>()))
                .ThrowsAsync(new HttpRequestException("notification service down"));

            (await Preview()).Summary!.TotalKeys.Should().Be(3);
        }

        [Fact]
        public async Task A_file_deleted_before_its_analysis_fails_the_review_with_file_not_found()
        {
            Upload("f1", "keys.json", _example1);
            var started = await Start();
            _files.Remove("f1");

            await Analyse(started.ReviewId!);

            (await Status(started.ReviewId!)).Response.ErrorCode.Should().Be("FILE_NOT_FOUND");
        }

        [Fact]
        public async Task A4_review_rows_outlive_the_ready_review_by_the_applied_grace()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();

            var stored = await Reviews.Find(new BsonDocument("_id", review.ReviewId)).SingleAsync();
            var row = await ReviewRows.Find(new BsonDocument("ReviewId", review.ReviewId)).FirstAsync();

            (row["ExpiresAt"].ToUniversalTime() - stored["CreatedAt"].ToUniversalTime()).Should().Be(TimeSpan.FromMinutes(30 + 60 + 60));
            (await _service.ApplyAsync(Apply(review))).StatusCode.Should().Be(200);
            var applied = await Reviews.Find(new BsonDocument("_id", review.ReviewId)).SingleAsync();
            (applied["ExpiresAt"].ToUniversalTime() - applied["AppliedAt"].ToUniversalTime()).Should().Be(TimeSpan.FromMinutes(60));
        }

        [Fact]
        public async Task C3_any_read_that_notices_the_timeout_fails_the_review_status_keys_and_apply()
        {
            Upload("f1", "keys.json", _example1);
            var keysRead = await Start();
            var applyRead = await Start();
            _clock.Advance(TimeSpan.FromMinutes(31));

            // The second preview replaced the first, so each read is checked on its own review.
            var keys = await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = applyRead.ReviewId });
            (keys.StatusCode, Code(keys.Response)).Should().Be((404, "REVIEW_NOT_FOUND"));
            var stored = await Reviews.Find(new BsonDocument("_id", applyRead.ReviewId)).SingleAsync();
            (stored["Status"].AsString, stored["ErrorCode"].AsString).Should().Be(("failed", "ANALYSIS_TIMED_OUT"));
            var apply = await _service.ApplyAsync(new UilmImportRequest { FileId = "f1", ReviewId = applyRead.ReviewId });
            (apply.StatusCode, Code(apply.Response)).Should().Be((400, "REVIEW_MISMATCH"));
            (await Status(keysRead.ReviewId!)).StatusCode.Should().Be(404);
        }

        [Fact]
        public async Task C3_the_timeout_noticed_by_apply_stores_the_failure()
        {
            Upload("f1", "keys.json", _example1);
            var started = await Start();
            _clock.Advance(TimeSpan.FromMinutes(45));

            var apply = await _service.ApplyAsync(new UilmImportRequest { FileId = "f1", ReviewId = started.ReviewId });

            (apply.StatusCode, Code(apply.Response)).Should().Be((400, "REVIEW_MISMATCH"));
            var stored = await Reviews.Find(new BsonDocument("_id", started.ReviewId)).SingleAsync();
            (stored["Status"].AsString, stored["ErrorCode"].AsString).Should().Be(("failed", "ANALYSIS_TIMED_OUT"));
        }

        [Fact]
        public async Task A3_an_applied_review_keeps_its_rows_when_a_later_preview_replaces_the_open_ones()
        {
            Upload("f1", "keys.json", _example1);
            var applied = await Preview();
            (await _service.ApplyAsync(Apply(applied))).StatusCode.Should().Be(200);
            var rows = await ReviewRows.CountDocumentsAsync(new BsonDocument("ReviewId", applied.ReviewId));

            await Start();

            (await Reviews.CountDocumentsAsync(new BsonDocument("_id", applied.ReviewId))).Should().Be(1);
            (await ReviewRows.CountDocumentsAsync(new BsonDocument("ReviewId", applied.ReviewId))).Should().Be(rows).And.BeGreaterThan(0);
        }

        [Fact]
        public async Task C17_a_review_id_longer_than_128_characters_is_invalid()
        {
            var status = await Status(new string('r', 129));
            var cancel = await _service.CancelReviewAsync(new UilmImportReviewIdRequest { ReviewId = new string('r', 129) });

            (status.StatusCode, cancel.StatusCode).Should().Be((400, 400));
        }

        // ---------------------------------------------------------------- apply without the file (#305 §6.5, §6.6)

        [Fact]
        public async Task C6_the_recomputed_fingerprint_sees_a_renamed_module_and_a_new_module_name_taken_meanwhile()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();

            await Modules.UpdateOneAsync(m => m.ItemId == "m1", Builders<BlocksLanguageModule>.Update.Set(m => m.ModuleName, "web-renamed"));
            var renamed = await _service.ApplyAsync(Apply(review));
            await Modules.UpdateOneAsync(m => m.ItemId == "m1", Builders<BlocksLanguageModule>.Update.Set(m => m.ModuleName, "web"));
            await Modules.InsertOneAsync(new BlocksLanguageModule { ItemId = "m2", ModuleName = "app" });
            var taken = await _service.ApplyAsync(Apply(review));
            await Modules.DeleteOneAsync(m => m.ItemId == "m2");
            var current = await _service.ApplyAsync(Apply(review));

            (renamed.StatusCode, Code(renamed.Response)).Should().Be((409, "KEYS_CHANGED_AFTER_REVIEW"));
            (taken.StatusCode, Code(taken.Response)).Should().Be((409, "KEYS_CHANGED_AFTER_REVIEW"));
            current.StatusCode.Should().Be(200);
        }

        [Fact]
        public async Task C6_the_fingerprint_recomputed_from_the_rows_equals_the_one_the_analysis_made_from_the_file_across_pages()
        {
            var rows = Enumerable.Range(0, UilmImportLimits.LookupChunkSize * 2 + 3)
                .Select(i => new FixtureRow(i % 3 == 0 ? "m1" : null, i % 3 == 0 ? "web" : "app-" + (i % 4), "k" + i, new Dictionary<string, string?> { ["en-US"] = "v" + i, [_projectLanguages[1]] = "" }))
                .Append(new FixtureRow(null, null, "blocked", new Dictionary<string, string?>()))
                .ToList();
            await Keys.InsertManyAsync(Enumerable.Range(0, 300).Select(i => UilmImportFixtures.StoredKey("m1", "k" + (i * 3), new Dictionary<string, string?> { ["en-US"] = "old" })));
            Upload("f1", "keys.csv", UilmImportFixtures.CsvFile(rows, _projectLanguages));
            var review = await Preview();
            var stored = await new UilmImportReviewRepository(_provider.Object, _clock).GetByIdAsync(review.ReviewId!);

            var recomputed = await UilmImportFingerprint.RecomputeAsync(stored!, _reviewRepository, _keyRepository, _languages.Object);

            recomputed.Should().Be(review.ReviewFingerprint);
        }

        [Fact]
        public async Task A6_a_review_stored_before_the_background_analysis_is_still_checked_by_reading_its_file()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();
            // What a review stored by the previous version looks like: no status and rows without incoming values.
            await Reviews.UpdateOneAsync(new BsonDocument("_id", review.ReviewId), new BsonDocument("$unset", new BsonDocument
            {
                { "Status", "" }, { "ReadyAt", "" }, { "ProjectKey", "" }, { "ExistingModuleIds", "" }, { "NewModules", "" },
            }));
            await ReviewRows.UpdateManyAsync(new BsonDocument("ReviewId", review.ReviewId), new BsonDocument("$unset", new BsonDocument
            {
                { "Incoming", "" }, { "IsPartiallyTranslated", "" }, { "Routes", "" }, { "NewModuleName", "" },
            }));
            var downloads = _downloads;

            (await Status(review.ReviewId!)).Response.Status.Should().Be("ready", "a review without a status is ready");
            (await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = review.ReviewId })).Response.TotalCount.Should().Be(3);
            Upload("f1", "keys.json", _example1.Replace("Home", "Home!", StringComparison.Ordinal));
            var changed = await _service.ApplyAsync(Apply(review));
            Upload("f1", "keys.json", _example1);
            var same = await _service.ApplyAsync(Apply(review));

            (changed.StatusCode, Code(changed.Response)).Should().Be((409, "FILE_CHANGED"));
            same.StatusCode.Should().Be(200);
            _downloads.Should().Be(downloads + 2);
        }

        // ---------------------------------------------------------------- store (H14)

        [Fact]
        public async Task H14_the_ttl_and_lookup_indexes_are_created_idempotently()
        {
            await UilmImportReviewRepository.CreateIndexesAsync(_database, CancellationToken.None);
            await UilmImportReviewRepository.CreateIndexesAsync(_database, CancellationToken.None);

            var reviewIndexes = await (await Reviews.Indexes.ListAsync()).ToListAsync();
            var rowIndexes = await (await ReviewRows.Indexes.ListAsync()).ToListAsync();

            reviewIndexes.Single(i => i["name"] == "ExpiresAt_ttl")["expireAfterSeconds"].ToInt32().Should().Be(0);
            rowIndexes.Single(i => i["name"] == "ExpiresAt_ttl")["expireAfterSeconds"].ToInt32().Should().Be(0);
            rowIndexes.Select(i => i["name"].AsString).Should().Contain(_lookupIndexes);
        }
    }
}
