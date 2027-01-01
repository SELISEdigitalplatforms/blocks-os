using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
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
using Newtonsoft.Json;
using StorageDriver;
using Xunit;
using BlocksLanguageKey = Localization.DomainService.Repositories.BlocksLanguageKey;
using KeyModel = Localization.DomainService.Services.Key;
using KeyTimeline = Localization.DomainService.Services.KeyTimeline;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>
    /// #304 (story #298 phase 1) against real MongoDB: the import write step skips unchanged keys, writes in chunks of
    /// 1,000 with their timeline rows, recounts once, looks up exact pairs and leaves one no-change row for an import
    /// that wrote nothing. Database commands are counted per collection.
    /// </summary>
    public sealed class UilmImportWriteStepMongoTests : IDisposable
    {
        private const string _user = "user-304";
        private const string _projectKey = "project-304";
        private static readonly string[] _g1 = { "g1" };
        private static readonly DateTime _stored = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_i304_" + Guid.NewGuid().ToString("N");
        private readonly string _tenantId = "i304-tenant-" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly Mock<IStorageDriverService> _storage = new();
        private readonly Mock<IKeyTimelineRepository> _timelineRepository = new();
        private readonly List<KeyTimeline> _timeline = new();
        private readonly List<(int Rows, string ProjectKey)> _timelineBatches = new();
        private readonly List<string> _clientNames = new();
        private readonly ConcurrentQueue<BsonDocument> _commands = new();
        private readonly KeyRepository _repository;
        private readonly UilmImportReviewRepository _reviews;
        private readonly Mock<ILanguageManagementService> _languages = new();
        private (string Name, byte[] Content) _file;
        private Func<HttpResponseMessage>? _response;
        private Mock<IGlossaryTerminologyService>? _terminology;

        public UilmImportWriteStepMongoTests()
        {
            TestBlocksContext.Set(_tenantId, _user);
            var settings = MongoClientSettings.FromConnectionString(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<MongoDB.Driver.Core.Events.CommandStartedEvent>(e =>
            {
                if (e.DatabaseNamespace?.DatabaseName == _databaseName)
                {
                    _commands.Enqueue(new BsonDocument { { "name", e.CommandName }, { "command", e.Command.DeepClone() } });
                }
            });
            _client = new MongoClient(settings);
            _database = _client.GetDatabase(_databaseName);
            _provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_database);
            _repository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);
            _reviews = new UilmImportReviewRepository(_provider.Object);
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(new List<Language> { new() { LanguageCode = "en-US", LanguageName = "English" } });
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync((GetFileRequest r) => new FileResponse { ItemId = r.FileId, Name = _file.Name, Url = "https://storage.test/" + r.FileId, SizeInBytes = _file.Content.LongLength });
            _timelineRepository.Setup(t => t.SaveKeyTimelineAsync(It.IsAny<KeyTimeline>())).Callback<KeyTimeline>(_timeline.Add).Returns(Task.CompletedTask);
            _timelineRepository.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>()))
                .Callback<List<KeyTimeline>, string>((rows, project) =>
                {
                    _timeline.AddRange(rows);
                    _timelineBatches.Add((rows.Count, project));
                })
                .Returns(Task.CompletedTask);

            Modules.InsertOne(new BlocksLanguageModule { ItemId = "m1", ModuleName = "web" });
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
            private readonly UilmImportWriteStepMongoTests _owner;
            public Handler(UilmImportWriteStepMongoTests owner) => _owner = owner;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(_owner._response?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_owner._file.Content) });
        }

        private IHttpClientFactory Http()
        {
            var http = new Mock<IHttpClientFactory>();
            http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns((string name) =>
            {
                _clientNames.Add(name);
                return new HttpClient(new Handler(this));
            });
            return http.Object;
        }

        private KeyManagementService Service(IKeyRepository? repository = null)
        {
            var provider = new Mock<IServiceProvider>();
            provider.Setup(p => p.GetService(typeof(IHttpClientFactory))).Returns(Http());
            provider.Setup(p => p.GetService(typeof(IUilmImportReviewRepository))).Returns(_reviews);
            provider.Setup(p => p.GetService(typeof(IGlossaryTerminologyService))).Returns(() => _terminology?.Object);

            return new KeyManagementService(repository ?? _repository, _timelineRepository.Object, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object, NullLogger<KeyManagementService>.Instance, _languages.Object,
                new Mock<IModuleManagementService>().Object, new Mock<IMessageClient>().Object, new Mock<IAssistantService>().Object,
                _storage.Object, new StorageHelper(NullLogger<StorageHelper>.Instance, _storage.Object), provider.Object,
                new Mock<INotificationService>().Object, new Mock<IGlossaryRepository>().Object);
        }

        private Task<UilmImportResult> Import(string name, string content, IKeyRepository? repository = null, string? contentHash = null, string? reviewId = null, string? projectKey = _projectKey)
        {
            _file = (name, Encoding.UTF8.GetBytes(content));
            return Service(repository).ImportUilmFileWithResultAsync(new UilmImportEvent
            {
                FileId = "f1", ProjectKey = projectKey, MessageCoRelationId = "c1", ContentHash = contentHash, ReviewId = reviewId,
            });
        }

        /// <summary>A review of the file analysed in the background (#305 §6.4), then applied, as the wizard leaves it for the worker.</summary>
        private async Task<UilmImportReviewDocument> AppliedReview(string name, string content, bool apply = true)
        {
            _file = (name, Encoding.UTF8.GetBytes(content));
            var now = DateTime.UtcNow;
            var review = new UilmImportReviewDocument
            {
                ItemId = Guid.NewGuid().ToString(), FileId = "f1", FileName = name, Status = UilmImportReviewStatus.Analysing,
                CreatedBy = _user, CreatedAt = now, ExpiresAt = now.AddMinutes(90),
            };
            await _reviews.CreateAsync(review);
            await new UilmImportAnalysisService(_reviews, _repository, _languages.Object, new UilmImportFileAccess(_storage.Object, Http()), new Mock<INotificationService>().Object,
                NullLogger<UilmImportAnalysisService>.Instance).AnalyseAsync(new UilmImportAnalysisEvent { ReviewId = review.ItemId, FileId = "f1", CreatedBy = _user });
            if (apply)
            {
                (await _reviews.MarkAppliedAsync(review.ItemId, _user, DateTime.UtcNow)).Should().BeTrue();
            }
            var stored = await _reviews.GetByIdAsync(review.ItemId);
            stored!.Status.Should().Be(UilmImportReviewStatus.Ready, stored.ErrorCode);
            return stored;
        }

        private Task<UilmImportResult> ImportReview(UilmImportReviewDocument review, IKeyRepository? repository = null) =>
            Service(repository).ImportUilmFileWithResultAsync(new UilmImportEvent
            {
                FileId = review.FileId, ProjectKey = _projectKey, MessageCoRelationId = "c1", ContentHash = review.ContentHash, ReviewId = review.ItemId,
            });

        private static BlocksLanguageKey StoredKey(string itemId, string moduleId, string keyName, string value) => new()
        {
            ItemId = itemId, ModuleId = moduleId, KeyName = keyName, Value = string.Empty, IsPartiallyTranslated = true,
            Resources = new[] { new Resource { Culture = "en-US", Value = value, CharacterLength = 10 } },
            Routes = new List<string> { "/home" },
            CreateDate = _stored, LastUpdateDate = _stored,
        };

        private static string Json(IEnumerable<(string Module, string Key, string Value)> rows) => JsonConvert.SerializeObject(rows.Select(r => new Dictionary<string, object>
        {
            ["Module"] = r.Module,
            ["KeyName"] = r.Key,
            ["Resources"] = new[] { new Dictionary<string, object> { ["Culture"] = "en-US", ["Value"] = r.Value } },
        }));

        private async Task<BlocksLanguageKey> Stored(string keyName) => await Keys.Find(k => k.KeyName == keyName).SingleAsync().ConfigureAwait(false);

        /// <summary>The commands sent to one collection since the queue was last cleared.</summary>
        private List<BsonDocument> Commands(string name, string collection) => _commands
            .Where(c => c["name"].AsString == name && c["command"].AsBsonDocument.GetValue(name, BsonNull.Value) is BsonString target && target.AsString == collection)
            .Select(c => c["command"].AsBsonDocument)
            .ToList();

        private void SeedKeys(int count, string prefix, string value)
        {
            Keys.InsertMany(Enumerable.Range(0, count).Select(i => StoredKey($"{prefix}-id-{i}", "m1", $"{prefix}.{i}", value)));
        }

        // ---------------------------------------------------------------- spec F6 (guarded update) and F4 (glossary violations)

        [Fact]
        public async Task F6_H11_a_key_changed_after_the_read_is_re_read_merged_and_written_with_both_changes()
        {
            var a = StoredKey("a-id", "m1", "a", "Alpha");
            a.Resources = new[] { a.Resources![0], new Resource { Culture = "de-DE", Value = "Alt" } };
            await Keys.InsertOneAsync(a);
            var proxy = KeyRepositoryProxy.Create(_repository);
            var edited = DateTime.UtcNow.AddMinutes(-1);
            proxy.BeforeCall = (name, call) =>
            {
                if (name == nameof(IKeyRepository.UpdateImportedKeysAsync) && call == 1)
                {
                    // A user saves the German value between the import's read and its write.
                    Keys.UpdateOne(k => k.ItemId == "a-id", Builders<BlocksLanguageKey>.Update
                        .Set(k => k.Resources, new[] { new Resource { Culture = "en-US", Value = "Alpha", CharacterLength = 10 }, new Resource { Culture = "de-DE", Value = "Neu" } })
                        .Set(k => k.LastUpdateDate, edited));
                }
            };

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Alpha 2") }), (IKeyRepository)(object)proxy);

            result.Should().BeEquivalentTo(new { Updated = 1, ErrorCode = (string?)null });
            var stored = await Stored("a");
            stored.Resources!.Select(r => (r.Culture, r.Value)).Should().BeEquivalentTo(new[] { ("en-US", "Alpha 2"), ("de-DE", "Neu") },
                "the user's German save is kept and the import's English value lands");
            stored.LastUpdateDate.Should().BeAfter(edited);
            _timeline.Should().ContainSingle().Which.PreviousData!.Resources!.Should().Contain(r => r.Culture == "de-DE" && r.Value == "Neu",
                "the timeline records what the import replaced");
        }

        [Fact]
        public async Task F6_C11_a_key_deleted_after_the_read_is_not_created_again_and_the_rest_is_written()
        {
            await Keys.InsertManyAsync(new[] { StoredKey("a-id", "m1", "a", "Alpha"), StoredKey("b-id", "m1", "b", "Beta") });
            var proxy = KeyRepositoryProxy.Create(_repository);
            proxy.BeforeCall = (name, call) =>
            {
                if (name == nameof(IKeyRepository.UpdateImportedKeysAsync) && call == 1)
                {
                    Keys.DeleteOne(k => k.ItemId == "a-id");
                }
            };

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Alpha 2"), ("web", "b", "Beta 2") }), (IKeyRepository)(object)proxy);

            result.ErrorCode.Should().BeNull();
            (await Keys.CountDocumentsAsync(k => k.KeyName == "a")).Should().Be(0, "an import never brings back a key someone deleted");
            (await Stored("b")).Resources!.Single().Value.Should().Be("Beta 2");
            _timeline.Select(t => t.EntityId).Should().Equal("b-id");
        }

        [Fact]
        public async Task F6_C12_a_key_that_keeps_changing_fails_the_import_as_partially_applied_after_three_attempts()
        {
            await Keys.InsertOneAsync(StoredKey("a-id", "m1", "a", "Alpha"));
            var proxy = KeyRepositoryProxy.Create(_repository);
            var attempts = 0;
            proxy.BeforeCall = (name, _) =>
            {
                if (name == nameof(IKeyRepository.UpdateImportedKeysAsync))
                {
                    attempts++;
                    Keys.UpdateOne(k => k.ItemId == "a-id", Builders<BlocksLanguageKey>.Update.Set(k => k.LastUpdateDate, DateTime.UtcNow.AddSeconds(-attempts)));
                }
            };

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Alpha 2") }), (IKeyRepository)(object)proxy);

            attempts.Should().Be(3);
            result.ErrorCode.Should().Be("PARTIALLY_APPLIED");
            (await Stored("a")).Resources!.Single().Value.Should().Be("Alpha", "the import never overwrote a newer save");
        }

        [Fact]
        public async Task F6_C11_an_applied_review_whose_key_is_deleted_during_the_write_does_not_create_it_again()
        {
            await Keys.InsertManyAsync(new[] { StoredKey("a-id", "m1", "a", "Alpha"), StoredKey("b-id", "m1", "b", "Beta") });
            var review = await AppliedReview("keys.json", Json(new[] { ("web", "a", "Alpha 2"), ("web", "b", "Beta 2") }));
            var proxy = KeyRepositoryProxy.Create(_repository);
            proxy.BeforeCall = (name, call) =>
            {
                // Deleted after the worker's check of the review, before its write.
                if (name == nameof(IKeyRepository.UpdateImportedKeysAsync) && call == 1)
                {
                    Keys.DeleteOne(k => k.ItemId == "a-id");
                }
            };

            var result = await ImportReview(review, (IKeyRepository)(object)proxy);

            result.ErrorCode.Should().BeNull();
            (await Keys.CountDocumentsAsync(k => k.KeyName == "a")).Should().Be(0);
            (await Stored("b")).Resources!.Single().Value.Should().Be("Beta 2");
            _timeline.Select(t => t.EntityId).Should().Equal("b-id");
        }

        [Fact]
        public async Task F4_H9_with_enforcement_on_the_import_stores_recomputed_violations_on_updates_and_inserts()
        {
            var a = StoredKey("a-id", "m1", "a", "Alpha");
            a.GlossaryIds = new List<string> { "g1" };
            a.GlossaryViolations = new List<KeyGlossaryViolation> { new() { Culture = "en-US", GlossaryId = "g-old", Term = "old", Kind = "missing" } };
            await Keys.InsertOneAsync(a);
            _terminology = new Mock<IGlossaryTerminologyService>();
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);
            var seen = new List<BlocksLanguageKey>();
            _terminology.Setup(t => t.ComputeKeyViolationsAsync(It.IsAny<IReadOnlyList<BlocksLanguageKey>>()))
                .ReturnsAsync((IReadOnlyList<BlocksLanguageKey> keys) =>
                {
                    seen.AddRange(keys);
                    return keys.Select(k => (List<KeyGlossaryViolation>?)new List<KeyGlossaryViolation>
                    {
                        new() { Culture = "en-US", GlossaryId = "g-" + k.KeyName, Term = k.Resources![0].Value!, Kind = "forbidden" },
                    }).ToList();
                });

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Alpha 2"), ("web", "c", "Gamma") }));

            result.Should().BeEquivalentTo(new { Updated = 1, Created = 1, ErrorCode = (string?)null });
            seen.Select(k => (k.KeyName, k.Resources![0].Value)).Should().BeEquivalentTo(new[] { ("a", "Alpha 2"), ("c", "Gamma") }, "violations are computed over the merged values");
            seen.Single(k => k.KeyName == "a").GlossaryIds.Should().BeEquivalentTo(_g1, "the matcher sees the key's stored glossary ids");
            var stored = await Stored("a");
            stored.GlossaryViolations!.Select(v => v.GlossaryId).Should().Equal("g-a");
            stored.GlossaryIds.Should().BeEquivalentTo(_g1, "an import never changes GlossaryIds");
            (await Stored("c")).GlossaryViolations!.Select(v => v.GlossaryId).Should().Equal("g-c");
        }

        [Fact]
        public async Task F4_C10_with_enforcement_off_the_stored_violations_stay_as_they_are()
        {
            var a = StoredKey("a-id", "m1", "a", "Alpha");
            a.GlossaryViolations = new List<KeyGlossaryViolation> { new() { Culture = "en-US", GlossaryId = "g-old", Term = "old", Kind = "missing" } };
            await Keys.InsertOneAsync(a);
            _terminology = new Mock<IGlossaryTerminologyService>();
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(false);

            await Import("keys.json", Json(new[] { ("web", "a", "Alpha 2") }));

            (await Stored("a")).GlossaryViolations!.Select(v => v.GlossaryId).Should().Equal("g-old");
            _terminology.Verify(t => t.ComputeKeyViolationsAsync(It.IsAny<IReadOnlyList<BlocksLanguageKey>>()), Times.Never);
        }

        [Fact]
        public async Task F4_C9_a_failed_recompute_keeps_the_stored_violations_and_the_import_still_writes()
        {
            var a = StoredKey("a-id", "m1", "a", "Alpha");
            a.GlossaryViolations = new List<KeyGlossaryViolation> { new() { Culture = "en-US", GlossaryId = "g-old", Term = "old", Kind = "missing" } };
            await Keys.InsertOneAsync(a);
            _terminology = new Mock<IGlossaryTerminologyService>();
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);
            _terminology.Setup(t => t.ComputeKeyViolationsAsync(It.IsAny<IReadOnlyList<BlocksLanguageKey>>())).ThrowsAsync(new InvalidOperationException("matcher down"));

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Alpha 2") }));

            result.Should().BeEquivalentTo(new { Updated = 1, ErrorCode = (string?)null });
            var stored = await Stored("a");
            stored.Resources!.Single().Value.Should().Be("Alpha 2");
            stored.GlossaryViolations!.Select(v => v.GlossaryId).Should().Equal("g-old");
        }

        // ---------------------------------------------------------------- #305 §6.7: the worker writes the applied review's rows

        [Fact]
        public async Task H8_an_applied_review_is_written_from_its_rows_without_reading_the_file()
        {
            Keys.InsertMany(new[] { StoredKey("a-id", "m1", "a", "Alpha"), StoredKey("b-id", "m1", "b", "Beta") });
            var review = await AppliedReview("keys.json", Json(new[] { ("web", "a", "Alpha"), ("web", "b", "Beta 2"), ("app", "c", "Gamma"), ("", "d", "blocked") }));
            var downloads = _clientNames.Count;
            _file = ("keys.json", Encoding.UTF8.GetBytes("[{ the file changed and is no longer valid"));

            var result = await ImportReview(review);

            result.Should().BeEquivalentTo(new UilmImportResult { Created = 1, Updated = 1, Unchanged = 1, Skipped = 1, NewModules = 1, SkippedLanguages = new List<string>(), ErrorCode = null });
            _clientNames.Should().HaveCount(downloads, "the worker reads no file");
            (await Stored("a")).LastUpdateDate.Should().Be(_stored, "an unchanged key is not written");
            var b = await Stored("b");
            b.Resources.Single().Value.Should().Be("Beta 2");
            b.IsPartiallyTranslated.Should().BeTrue("the file does not carry the flag, so the stored one stays");
            b.Routes.Should().Equal("/home");
            var c = await Stored("c");
            (await Modules.Find(m => m.ModuleName == "app").SingleAsync()).ItemId.Should().Be(c.ModuleId);
            (await Modules.Find(m => m.ModuleName == "app").SingleAsync()).ItemId.Should().Be(review.NewModules!.Single().ItemId);
            (await Keys.CountDocumentsAsync(k => k.KeyName == "d")).Should().Be(0);
            _timeline.Select(t => t.LogFrom).Should().BeEquivalentTo(new[] { "UilmImport.Update", "UilmImport.Insert" });
            _timeline.Select(t => t.OperationId).Distinct().Should().ContainSingle();
            _timelineBatches.Should().OnlyContain(b => b.ProjectKey == _projectKey);
        }

        [Fact]
        public async Task C6_a_reviewed_key_edited_after_the_apply_check_refuses_the_import_and_writes_nothing()
        {
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Alpha"));
            var review = await AppliedReview("keys.json", Json(new[] { ("web", "a", "Alpha 2"), ("app", "c", "Gamma") }));
            await Keys.UpdateOneAsync(k => k.ItemId == "a-id", Builders<BlocksLanguageKey>.Update.Set(k => k.LastUpdateDate, DateTime.UtcNow));

            var result = await ImportReview(review);

            result.ErrorCode.Should().Be("KEYS_CHANGED_AFTER_REVIEW");
            (await Stored("a")).Resources.Single().Value.Should().Be("Alpha");
            (await Keys.CountDocumentsAsync(FilterDefinition<BlocksLanguageKey>.Empty)).Should().Be(1);
            (await Modules.CountDocumentsAsync(FilterDefinition<BlocksLanguageModule>.Empty)).Should().Be(1);
            _timeline.Should().BeEmpty();
        }

        [Fact]
        public async Task H8_a_key_of_a_later_page_edited_while_the_import_runs_is_merged_never_refused()
        {
            var count = UilmImportLimits.WriteChunkSize + 10;
            SeedKeys(count, "p", "old");
            var review = await AppliedReview("keys.json", Json(Enumerable.Range(0, count).Select(i => ("web", $"p.{i}", "new"))));
            var proxy = KeyRepositoryProxy.Create(_repository);
            // Before the second page is read, another user adds a language value to one of its keys.
            proxy.BeforeCall = (name, call) =>
            {
                if (name == nameof(IKeyRepository.GetKeysForImportAsync) && call == 2)
                {
                    Keys.UpdateOne(k => k.KeyName == $"p.{count - 1}", Builders<BlocksLanguageKey>.Update
                        .Set(k => k.Resources, new[] { new Resource { Culture = "en-US", Value = "old" }, new Resource { Culture = "c2", Value = "edited" } })
                        .Set(k => k.LastUpdateDate, DateTime.UtcNow));
                }
            };

            var result = await ImportReview(review, (IKeyRepository)(object)proxy);

            result.Should().BeEquivalentTo(new { Updated = count, ErrorCode = (string?)null });
            (await Stored($"p.{count - 1}")).Resources.Select(r => (r.Culture, r.Value)).Should().BeEquivalentTo(new[] { ("en-US", "new"), ("c2", "edited") });
            (await Stored("p.0")).Resources.Single().Value.Should().Be("new");
        }

        [Fact]
        public async Task A5_a_review_that_is_gone_or_was_never_applied_imports_nothing()
        {
            var notApplied = await AppliedReview("keys.json", Json(new[] { ("web", "a", "Alpha") }), apply: false);
            var gone = await AppliedReview("keys.json", Json(new[] { ("web", "a", "Alpha") }));
            await _reviews.DeleteRowsAsync(gone.ItemId);
            await _database.GetCollection<UilmImportReviewDocument>(UilmImportReviewRepository.ReviewsCollection).DeleteOneAsync(r => r.ItemId == gone.ItemId);

            (await ImportReview(notApplied)).ErrorCode.Should().Be("IMPORT_FAILED");
            (await ImportReview(gone)).ErrorCode.Should().Be("IMPORT_FAILED");
            (await Keys.CountDocumentsAsync(FilterDefinition<BlocksLanguageKey>.Empty)).Should().Be(0);
            _timeline.Should().BeEmpty();
        }

        [Fact]
        public async Task C7_a_failure_while_writing_review_rows_is_partially_applied_and_recounts()
        {
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Alpha"));
            var review = await AppliedReview("keys.json", Json(new[] { ("web", "a", "Alpha 2"), ("app", "c", "Gamma") }));
            var proxy = KeyRepositoryProxy.Create(_repository);
            proxy.FailOnCall = (name, _) => name == nameof(IKeyRepository.InsertOrMergeResourceKeysAsync);

            var result = await ImportReview(review, (IKeyRepository)(object)proxy);

            result.ErrorCode.Should().Be("PARTIALLY_APPLIED");
            proxy.Recounted.Should().NotBeEmpty();
        }

        // ---------------------------------------------------------------- H1, H2, H3, H8

        [Fact]
        public async Task H1_H3_Example1_only_new_and_changed_keys_are_written_with_one_row_each_under_one_operation()
        {
            Keys.InsertMany(new[] { StoredKey("a-id", "m1", "a", "Alpha"), StoredKey("b-id", "m1", "b", "Beta"), StoredKey("c-id", "m1", "c", "Gamma") });

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Alpha!"), ("web", "b", "Beta"), ("web", "c", "Gamma"), ("web", "d", "Delta") }));

            result.Should().BeEquivalentTo(new UilmImportResult { Created = 1, Updated = 1, Unchanged = 2, Skipped = 0, NewModules = 0, SkippedLanguages = new List<string>(), ErrorCode = null });
            (await Stored("a")).LastUpdateDate.Should().BeAfter(_stored);
            (await Stored("a")).Resources.Single().Value.Should().Be("Alpha!");
            (await Stored("b")).LastUpdateDate.Should().Be(_stored, "an unchanged key is not written");
            (await Stored("c")).LastUpdateDate.Should().Be(_stored);
            (await Stored("d")).Resources.Single().Value.Should().Be("Delta");

            _timeline.Select(t => (t.LogFrom, t.EntityId)).Should().BeEquivalentTo(new[] { ("UilmImport.Update", "a-id"), ("UilmImport.Insert", (await Stored("d")).ItemId) });
            _timeline.Select(t => t.OperationId).Distinct().Should().ContainSingle();
            _timeline.Should().OnlyContain(t => t.UserId == _user);
            _timelineBatches.Should().OnlyContain(b => b.ProjectKey == _projectKey, "rows go to the import's project");

            var previous = _timeline.Single(t => t.LogFrom == "UilmImport.Update").PreviousData!;
            previous.Should().BeEquivalentTo(new { ItemId = "a-id", ModuleId = "m1", KeyName = "a", IsPartiallyTranslated = true, Routes = new[] { "/home" }, CreateDate = _stored, LastUpdateDate = _stored });
            previous.Resources.Single().Value.Should().Be("Alpha");
            _timeline.Single(t => t.LogFrom == "UilmImport.Insert").PreviousData.Should().BeNull();
        }

        [Fact]
        public async Task H2_A6_a_wizard_import_of_a_review_stored_before_the_background_analysis_reads_its_file_and_writes_only_new_and_changed_keys()
        {
            Keys.InsertMany(new[] { StoredKey("a-id", "m1", "a", "Alpha"), StoredKey("b-id", "m1", "b", "Beta") });
            var content = Json(new[] { ("web", "a", "Alpha"), ("web", "b", "Beta 2") });
            // The previous version stored reviews without a status.
            await _reviews.SaveAsync(new UilmImportReviewDocument
            {
                ItemId = "review-1", FileId = "f1", FileName = "keys.json", CreatedBy = _user, CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddMinutes(60), AppliedAt = DateTime.UtcNow,
            }, Array.Empty<UilmImportReviewKeyDocument>());

            var result = await Import("keys.json", content, contentHash: UilmImportAnalyzer.Hash(Encoding.UTF8.GetBytes(content)), reviewId: "review-1");

            result.Should().BeEquivalentTo(new { Created = 0, Updated = 1, Unchanged = 1, ErrorCode = (string?)null });
            (await Stored("a")).LastUpdateDate.Should().Be(_stored);
            _timeline.Should().ContainSingle().Which.EntityId.Should().Be("b-id");
        }

        [Fact]
        public async Task H8_rollback_of_an_import_update_row_restores_the_previous_key()
        {
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Alpha"));
            await Import("keys.json", Json(new[] { ("web", "a", "Changed") }));
            var row = _timeline.Single(t => t.LogFrom == "UilmImport.Update");
            row.ItemId = "row-1";
            _timelineRepository.Setup(t => t.GetTimelineByItemIdAsync("row-1")).ReturnsAsync(row);

            var rollback = await Service().RollbackAsync(new RollbackRequest { ItemId = "row-1" });

            rollback.IsSuccess.Should().BeTrue();
            var restored = await Stored("a");
            restored.Resources.Single().Value.Should().Be("Alpha");
            restored.Routes.Should().Equal("/home");
            restored.IsPartiallyTranslated.Should().BeTrue();
        }

        [Fact]
        public async Task H4_a_length_only_change_is_written_with_one_update_row()
        {
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Save"));

            var result = await Import("keys.csv", "ItemId,ModuleId,Module,KeyName,en-US,en-US_CharacterLength\n,m1,web,a,Save,20\n");

            result.Updated.Should().Be(1);
            (await Stored("a")).Resources.Single().CharacterLength.Should().Be(20);
            _timeline.Should().ContainSingle().Which.LogFrom.Should().Be("UilmImport.Update");
        }

        // ---------------------------------------------------------------- H6, C1, C4, C5

        [Fact]
        public async Task H6_Example3_an_import_that_writes_no_key_leaves_one_no_change_row()
        {
            Keys.InsertMany(new[] { StoredKey("a-id", "m1", "a", "Alpha"), StoredKey("b-id", "m1", "b", "Beta") });
            _commands.Clear();

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Alpha"), ("web", "b", "Beta") }));

            result.Should().BeEquivalentTo(new { Created = 0, Updated = 0, Unchanged = 2, ErrorCode = (string?)null });
            var row = _timeline.Should().ContainSingle().Which;
            row.Should().BeEquivalentTo(new { LogFrom = "UilmImport.NoChange", EntityId = (string?)null, CurrentData = (BlocksLanguageKey?)null, PreviousData = (BlocksLanguageKey?)null, UserId = _user });
            row.OperationId.Should().NotBeNullOrEmpty();
            _timelineBatches.Should().Equal((1, _projectKey));
            (await Stored("a")).LastUpdateDate.Should().Be(_stored);
            Commands("update", "BlocksLanguageKeys").Should().BeEmpty();
            Commands("insert", "BlocksLanguageKeys").Should().BeEmpty();
            Commands("aggregate", "UilmResourceKeys").Should().BeEmpty("nothing written, nothing recounted");
        }

        [Fact]
        public async Task C5_a_failed_no_change_row_is_logged_and_keeps_the_result()
        {
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Alpha"));
            _timelineRepository.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>())).ThrowsAsync(new MongoException("timeline down"));

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Alpha") }));

            result.ErrorCode.Should().BeNull();
            result.Unchanged.Should().Be(1);
        }

        [Fact]
        public async Task C5_a_failed_timeline_chunk_is_logged_and_keeps_the_written_keys_and_the_result()
        {
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Alpha"));
            _timelineRepository.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>())).ThrowsAsync(new MongoException("timeline down"));

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Changed") }));

            result.Should().BeEquivalentTo(new { Updated = 1, ErrorCode = (string?)null });
            (await Stored("a")).Resources.Single().Value.Should().Be("Changed");
        }

        [Fact]
        public async Task C1_refused_and_unreadable_files_write_no_key_and_no_no_change_row()
        {
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Alpha"));
            var unchanged = Json(new[] { ("web", "a", "Alpha") });

            (await Import("keys.json", "[{\"KeyName\":")).ErrorCode.Should().Be("INVALID_FILE");
            (await Import("keys.csv", "ItemId,Module,en-US\n,web,x\n")).ErrorCode.Should().Be("MISSING_COLUMNS");
            (await Import("keys.txt", "x")).ErrorCode.Should().Be("UNSUPPORTED_FILE_TYPE");
            (await Import("keys.json", unchanged, contentHash: new string('0', 64))).ErrorCode.Should().Be("FILE_CHANGED");
            _response = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
            (await Import("keys.json", unchanged)).ErrorCode.Should().Be("FILE_DOWNLOAD_FAILED");
            _response = () => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.");
            (await Import("keys.json", unchanged)).ErrorCode.Should().Be("FILE_DOWNLOAD_FAILED", "a download timeout is a failed download");
            _response = null;
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>())).ReturnsAsync((FileResponse?)null);
            (await Import("keys.json", unchanged)).ErrorCode.Should().Be("FILE_NOT_FOUND");

            _timeline.Should().BeEmpty();
            (await Stored("a")).LastUpdateDate.Should().Be(_stored);
        }

        [Fact]
        public async Task C9_a_direct_xlf_import_is_refused_and_writes_no_key_and_no_timeline_row()
        {
            const string xlf = "<?xml version=\"1.0\" encoding=\"utf-8\"?><xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">" +
                               "<file source-language=\"en\" target-language=\"en\" original=\"web\"><body><trans-unit id=\"1\"><source>Hello</source><target>Hello</target></trans-unit></body></file></xliff>";

            var result = await Import("messages.en.xlf", xlf);

            result.ErrorCode.Should().Be("XLF_REVIEW_REQUIRED");
            _timeline.Should().BeEmpty();
            (await Keys.CountDocumentsAsync(FilterDefinition<BlocksLanguageKey>.Empty)).Should().Be(0);
        }

        // ---------------------------------------------------------------- H9, H10, H11 (§5 counts)

        [Fact]
        public async Task H9_H10_H11_Example6_writes_lookups_and_recount_stay_within_the_command_budget()
        {
            SeedKeys(1_200, "chg", "old");
            SeedKeys(300, "same", "old");
            var rows = Enumerable.Range(0, 1_200).Select(i => ("web", $"chg.{i}", "new"))
                .Concat(Enumerable.Range(0, 300).Select(i => ("web", $"same.{i}", "old")))
                .Concat(Enumerable.Range(0, 1_500).Select(i => ("web", $"new.{i}", "fresh")))
                .ToList();
            _commands.Clear();

            var result = await Import("keys.json", Json(rows));

            result.Should().BeEquivalentTo(new { Created = 1_500, Updated = 1_200, Unchanged = 300, ErrorCode = (string?)null });
            (await Keys.CountDocumentsAsync(k => k.LastUpdateDate == _stored)).Should().Be(300);

            var updates = Commands("update", "BlocksLanguageKeys");
            updates.Should().HaveCount(2, "1,200 updates in chunks of 1,000");
            updates.Should().OnlyContain(c => c["ordered"].AsBoolean == false);
            updates.Sum(c => c["updates"].AsBsonArray.Count).Should().Be(1_200);
            var inserts = Commands("insert", "BlocksLanguageKeys");
            inserts.Should().HaveCount(2, "1,500 inserts in chunks of 1,000");
            inserts.Should().OnlyContain(c => c["ordered"].AsBoolean == false);

            var finds = Commands("find", "BlocksLanguageKeys");
            finds.Should().HaveCount(3, "3,000 pairs of an existing module, 1,000 per query");
            finds.Should().OnlyContain(c => c.Contains("projection"));
            // Spec F4: GlossaryIds (the matcher's input) and GlossaryViolations are read too.
            finds[0]["projection"].AsBsonDocument.Names.Should().BeEquivalentTo("_id", "ModuleId", "KeyName", "Resources", "Routes", "IsPartiallyTranslated", "CreateDate", "LastUpdateDate", "GlossaryIds", "GlossaryViolations");

            Commands("aggregate", "UilmResourceKeys").Should().ContainSingle("one recount for the touched modules");
            Commands("count", "UilmResourceKeys").Should().BeEmpty();
            Commands("update", "UilmApplications").Concat(Commands("update", "BlocksLanguageApplications"))
                .Count(c => c.ToJson().Contains("NumberOfKeys", StringComparison.Ordinal)).Should().BeLessThanOrEqualTo(2, "the recount is at most two bulk writes");

            _timelineBatches.Select(b => b.Rows).Should().Equal(1_000, 200, 1_000, 500);
            _timeline.Should().HaveCount(2_700);
            _timeline.Select(t => t.OperationId).Distinct().Should().ContainSingle();
        }

        [Fact]
        public async Task C7_Example7_the_lookup_never_matches_a_name_of_another_module()
        {
            Modules.InsertOne(new BlocksLanguageModule { ItemId = "m2", ModuleName = "app" });
            Keys.InsertMany(new[] { StoredKey("m1-b", "m1", "b", "x"), StoredKey("m2-a", "m2", "a", "x") });

            var result = await Import("keys.json", Json(new[] { ("web", "a", "x"), ("app", "b", "x") }));

            result.Created.Should().Be(2, "(m1, a) and (m2, b) do not exist");
            result.Unchanged.Should().Be(0);
        }

        // ---------------------------------------------------------------- C2, C6, C12

        [Fact]
        public async Task C2_a_failure_on_the_second_chunk_is_partially_applied_keeps_the_first_chunk_and_recounts()
        {
            SeedKeys(1_001, "chg", "old");
            var proxy = KeyRepositoryProxy.Create(_repository);
            proxy.FailOnCall = (name, call) => name == nameof(IKeyRepository.UpdateImportedKeysAsync) && call == 2;

            var result = await Import("keys.json", Json(Enumerable.Range(0, 1_001).Select(i => ("web", $"chg.{i}", "new"))), (IKeyRepository)(object)proxy);

            result.ErrorCode.Should().Be("PARTIALLY_APPLIED");
            (await Keys.CountDocumentsAsync(k => k.LastUpdateDate != _stored)).Should().Be(1_000, "the first chunk stays written");
            _timeline.Should().HaveCount(1_000).And.OnlyContain(t => t.LogFrom == "UilmImport.Update");
            proxy.Recounted.Should().Equal("m1");
        }

        [Fact]
        public async Task C2_a_failure_before_writing_is_import_failed_and_writes_nothing()
        {
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Alpha"));
            var proxy = KeyRepositoryProxy.Create(_repository);
            proxy.FailOnCall = (name, _) => name == nameof(IKeyRepository.GetKeysForImportAsync);

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Changed") }), (IKeyRepository)(object)proxy);

            result.ErrorCode.Should().Be("IMPORT_FAILED");
            _timeline.Should().BeEmpty();
            proxy.Recounted.Should().BeEmpty();
        }

        [Fact]
        public async Task C6_repeated_new_keys_are_written_once_and_keys_merged_into_another_writers_row_get_no_insert_row()
        {
            var repeated = await Import("keys.json", Json(new[] { ("web", "n", "one"), ("web", "n", "two") }));

            repeated.Created.Should().Be(1);
            (await Stored("n")).Resources.Single().Value.Should().Be("two");
            _timeline.Should().ContainSingle().Which.LogFrom.Should().Be("UilmImport.Insert");

            _timeline.Clear();
            var proxy = KeyRepositoryProxy.Create(_repository);
            proxy.MergeAllInserts = true;
            var merged = await Import("keys.json", Json(new[] { ("web", "m", "x") }), (IKeyRepository)(object)proxy);

            merged.Created.Should().Be(1);
            _timeline.Should().BeEmpty("a merged key gets no Insert row, and the import did write, so no no-change row");
        }

        [Fact]
        public async Task C12_a_module_none_of_whose_keys_is_written_is_neither_updated_nor_recounted()
        {
            Modules.InsertOne(new BlocksLanguageModule { ItemId = "m2", ModuleName = "app" });
            Keys.InsertMany(new[] { StoredKey("a-id", "m1", "a", "Alpha"), StoredKey("b-id", "m2", "b", "Beta") });
            var proxy = KeyRepositoryProxy.Create(_repository);

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Alpha"), ("app", "b", "Beta 2") }), (IKeyRepository)(object)proxy);

            result.Should().BeEquivalentTo(new { Updated = 1, Unchanged = 1 });
            proxy.Recounted.Should().Equal("m2");
            proxy.UpdatedModules.Should().Equal("m2");
        }

        [Fact]
        public async Task H6_without_a_project_key_the_rows_go_to_the_context_tenant()
        {
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Alpha"));

            await Import("keys.json", Json(new[] { ("web", "a", "Alpha") }), projectKey: null);

            _timelineBatches.Should().Equal((1, _tenantId));
        }

        [Fact]
        public async Task C2_a_failure_on_the_first_key_chunk_after_the_modules_are_saved_is_partially_applied()
        {
            // The write stage starts with the module writes, as before #304, so a failure from there on may have
            // written data and is reported as partially applied.
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Alpha"));
            var proxy = KeyRepositoryProxy.Create(_repository);
            proxy.FailOnCall = (name, _) => name == nameof(IKeyRepository.UpdateImportedKeysAsync);

            var result = await Import("keys.json", Json(new[] { ("web", "a", "Changed") }), (IKeyRepository)(object)proxy);

            result.ErrorCode.Should().Be("PARTIALLY_APPLIED");
            _timeline.Should().BeEmpty();
            proxy.Recounted.Should().Equal("m1");
        }

        // ---------------------------------------------------------------- H13

        [Fact]
        public async Task H13_the_download_uses_the_named_client()
        {
            Keys.InsertOne(StoredKey("a-id", "m1", "a", "Alpha"));

            await Import("keys.json", Json(new[] { ("web", "a", "Alpha") }));

            _clientNames.Should().Equal(UilmImportFileReader.HttpClientName);
        }
    }

#pragma warning disable CA1812, CA1852 // created by DispatchProxy.Create
    /// <summary>Forwards to a real repository; can fail a given call, merge every insert, and records recounts and module updates.</summary>
    internal class KeyRepositoryProxy : DispatchProxy
    {
        private readonly Dictionary<string, int> _calls = new();
        public IKeyRepository Target { get; set; } = null!;
        public Func<string, int, bool>? FailOnCall { get; set; }
        public Action<string, int>? BeforeCall { get; set; }
        public bool MergeAllInserts { get; set; }
        public List<string> Recounted { get; } = new();
        public List<string> UpdatedModules { get; } = new();

        public static KeyRepositoryProxy Create(IKeyRepository target)
        {
            var proxy = (KeyRepositoryProxy)(object)Create<IKeyRepository, KeyRepositoryProxy>();
            proxy.Target = target;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            var call = _calls[targetMethod.Name] = _calls.GetValueOrDefault(targetMethod.Name) + 1;
            BeforeCall?.Invoke(targetMethod.Name, call);
            if (FailOnCall?.Invoke(targetMethod.Name, call) == true)
            {
                throw new MongoException("connection lost in " + targetMethod.Name);
            }
            if (MergeAllInserts && targetMethod.Name == nameof(IKeyRepository.InsertOrMergeResourceKeysAsync))
            {
                return Task.FromResult(((List<BlocksLanguageKey>)args![0]!).ToList());
            }
            if (targetMethod.Name == nameof(IKeyRepository.UpdateKeysCountOfAppsAsync))
            {
                Recounted.AddRange((IReadOnlyCollection<string>)args![0]!);
            }
            if (targetMethod.Name == nameof(IKeyRepository.UpdateBulkUilmApplications))
            {
                UpdatedModules.AddRange(((List<BlocksLanguageModule>)args![0]!).Select(m => m.ItemId));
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
