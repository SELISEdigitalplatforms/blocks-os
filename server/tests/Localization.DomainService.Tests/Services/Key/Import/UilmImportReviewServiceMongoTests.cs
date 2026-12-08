using System.Net;
using System.Text;
using Blocks.Genesis;
using DomainService.Storage;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.Import;
using Localization.DomainService.Services;
using Localization.DomainService.Services.Import;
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
    /// SPEC20 §6.2–§6.6 against real MongoDB (EphemeralMongo, or BLOCKS_TEST_MONGO_URI): the review, its pages and the
    /// checked apply, with the real key and review repositories. Storage is stubbed.
    /// </summary>
    public sealed class UilmImportReviewServiceMongoTests : IDisposable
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
        private readonly List<UilmImportRequest> _queued = new();
        private readonly Dictionary<string, (string Name, byte[] Content, HttpStatusCode Status, long Size)> _files = new();
        private readonly KeyRepository _keyRepository;
        private readonly UilmImportReviewRepository _reviewRepository;
        private readonly UilmImportReviewService _service;
        private int _downloads;

        public UilmImportReviewServiceMongoTests()
        {
            TestBlocksContext.Set(_tenantId, _user);
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_database);
            _keyRepository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);
            _reviewRepository = new UilmImportReviewRepository(_provider.Object);

            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(() => _projectLanguages.Select(c => new Language { LanguageCode = c, LanguageName = c }).ToList());
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync((GetFileRequest r) => _files.TryGetValue(r.FileId, out var f)
                    ? new FileResponse { ItemId = r.FileId, Name = f.Name, Url = "https://storage.test/" + r.FileId, SizeInBytes = f.Size }
                    : null);
            _keyManagement.Setup(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>()))
                .Callback<UilmImportRequest>(r => { lock (_queued) _queued.Add(r); })
                .Returns(Task.CompletedTask);

            var http = new Mock<IHttpClientFactory>();
            http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new FileHandler(this)));

            _service = new UilmImportReviewService(_keyRepository, _languages.Object, _reviewRepository, _storage.Object, http.Object,
                _keyManagement.Object, NullLogger<UilmImportReviewService>.Instance);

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

        private async Task<UilmImportReviewResponse> Preview(string fileId = "f1")
        {
            var outcome = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = fileId }).ConfigureAwait(false);
            outcome.StatusCode.Should().Be(200, string.Join(",", outcome.Response.Errors?.Values ?? Array.Empty<string>()));
            return outcome.Response;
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
            (stored["ExpiresAt"].ToUniversalTime() - stored["CreatedAt"].ToUniversalTime()).Should().Be(TimeSpan.FromMinutes(60));
            review.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddMinutes(60), TimeSpan.FromMinutes(1));
            (await ReviewRows.CountDocumentsAsync(new BsonDocument("ReviewId", review.ReviewId))).Should().Be(3);

            (await Modules.CountDocumentsAsync(FilterDefinition<BlocksLanguageModule>.Empty)).Should().Be(1);
            var keysAfter = await Keys.Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync();
            keysAfter.Should().BeEquivalentTo(keysBefore);
            _keyManagement.Verify(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>()), Times.Never);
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
        public async Task A_failed_download_is_502_and_a_file_over_the_limit_is_413_without_downloading()
        {
            Upload("broken", "keys.json", Encoding.UTF8.GetBytes("gone"), HttpStatusCode.InternalServerError);
            Upload("big", "keys.json", Encoding.UTF8.GetBytes("[]"), size: UilmImportLimits.MaxFileBytes + 1);

            var broken = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = "broken" });
            var big = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = "big" });

            (broken.StatusCode, Code(broken.Response)).Should().Be((502, "FILE_DOWNLOAD_FAILED"));
            (big.StatusCode, Code(big.Response)).Should().Be((413, "FILE_TOO_LARGE"));
            _downloads.Should().Be(1, "only the first file was downloaded");
        }

        [Theory]
        [InlineData("notes.txt", "UNSUPPORTED_FILE_TYPE")]
        [InlineData("messages.de.xlf", "UNSUPPORTED_FILE_TYPE")]
        [InlineData("keys.json", "INVALID_FILE")]
        public async Task C6_C7_a_refused_file_stores_no_review(string name, string code)
        {
            Upload("f1", name, "{ broken");

            var outcome = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = "f1" });

            (outcome.StatusCode, Code(outcome.Response)).Should().Be((400, code));
            (await Reviews.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
        }

        [Fact]
        public async Task Example4_and_6_limits_and_missing_columns_are_400_with_problems_and_store_nothing()
        {
            Upload("many", "big.json", UilmImportFixtures.Json(Enumerable.Range(0, 20_001).Select(i => new FixtureRow(null, "m", "k" + i, new Dictionary<string, string?>()))));
            Upload("cols", "keys.csv", "ItemId,ModuleId,Module,en-US\n,m1,web,Save\n");

            var many = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = "many" });
            var cols = await _service.PreviewAsync(new UilmImportPreviewRequest { FileId = "cols" });

            (many.StatusCode, Code(many.Response)).Should().Be((400, "TOO_MANY_KEYS"));
            (cols.StatusCode, Code(cols.Response)).Should().Be((400, "MISSING_COLUMNS"));
            cols.Response.Problems.Should().ContainSingle().Which.Should().BeEquivalentTo(new UilmImportProblem { Row = 0, Message = "KeyName" });
            // The console's HTTP client keeps only `errors`, so the problems travel there too.
            cols.Response.Errors!["Problems"].Should().Be("[{\"row\":0,\"message\":\"KeyName\"}]");
            many.Response.Errors!.Should().NotContainKey("Problems");
            (await Reviews.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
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
            await Reviews.UpdateOneAsync(new BsonDocument("_id", review.ReviewId), Builders<BsonDocument>.Update.Set("ExpiresAt", DateTime.UtcNow.AddSeconds(-1)));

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
        public async Task C10_a_file_whose_bytes_changed_after_the_review_is_409()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();
            Upload("f1", "keys.json", _example1.Replace("Sichern", "Speichern!", StringComparison.Ordinal));

            var outcome = await _service.ApplyAsync(Apply(review));

            (outcome.StatusCode, Code(outcome.Response)).Should().Be((409, "FILE_CHANGED"));
            _queued.Should().BeEmpty();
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
