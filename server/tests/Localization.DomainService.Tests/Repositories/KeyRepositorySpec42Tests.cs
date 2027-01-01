using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Tests.Shared;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>
    /// SPEC42 repository changes against real MongoDB: the IsPartiallyTranslated filter (finding 12, H16) and the
    /// bulk translate progress field ExpectedBatches (finding 7).
    /// </summary>
    public sealed class KeyRepositorySpec42Tests : IDisposable
    {
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec42_repo_" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly IMongoCollection<Key> _keys;
        private readonly KeyRepository _repo;
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _commands = new();
        private static readonly string[] M1 = { "m1" };
        private static readonly string[] D1 = { "d1" };
        private static readonly string[] P1P3 = { "p1", "p3" };

        public KeyRepositorySpec42Tests()
        {
            TestBlocksContext.Set("spec42-repo");
            var settings = MongoClientSettings.FromConnectionString(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<MongoDB.Driver.Core.Events.CommandStartedEvent>(e =>
            {
                if (e.DatabaseNamespace?.DatabaseName == _databaseName) _commands.Enqueue(e.CommandName);
            });
            _client = new MongoClient(settings);
            _database = _client.GetDatabase(_databaseName);
            _database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            _keys = _database.GetCollection<Key>("BlocksLanguageKeys");
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database);
            _repo = new KeyRepository(provider.Object, NullLogger<KeyRepository>.Instance);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        [Fact]
        public async Task H18_a_single_delete_returns_the_whole_deleted_document_with_one_database_command()
        {
            var stored = new Key
            {
                ItemId = "d1", KeyName = "greeting", ModuleId = "m1", Context = "home page", GlossaryIds = ["g1"],
                Resources = [new Resource { Culture = "en-US", Value = "Hello" }, new Resource { Culture = "de-DE", Value = "Hallo" }],
            };
            await _keys.InsertOneAsync(stored);
            _commands.Clear();

            var result = await _repo.DeleteKeysWithSnapshotsAsync(D1);

            _commands.Should().Equal("findAndModify");
            result.Errors.Should().BeEmpty();
            var deleted = result.Deleted.Should().ContainSingle().Subject;
            deleted.ItemId.Should().Be("d1");
            deleted.KeyName.Should().Be("greeting");
            deleted.Context.Should().Be("home page");
            deleted.GlossaryIds.Should().Equal("g1");
            deleted.Resources!.Select(r => (r.Culture, r.Value)).Should().Equal(("en-US", "Hello"), ("de-DE", "Hallo"));
            (await _keys.CountDocumentsAsync(k => k.ItemId == "d1")).Should().Be(0);
        }

        private async Task SeedAsync() => await _keys.InsertManyAsync(new[]
        {
            new Key { ItemId = "p1", KeyName = "a", ModuleId = "m1", IsPartiallyTranslated = true, Resources = Array.Empty<Resource>() },
            new Key { ItemId = "p2", KeyName = "b", ModuleId = "m1", IsPartiallyTranslated = false, Resources = Array.Empty<Resource>() },
            new Key { ItemId = "p3", KeyName = "c", ModuleId = "m2", IsPartiallyTranslated = true, Resources = Array.Empty<Resource>() },
        });

        [Fact]
        public async Task H16_IsPartiallyTranslated_true_returns_only_flagged_keys()
        {
            await SeedAsync();

            var result = await _repo.GetAllKeysAsync(new GetKeysRequest { PageSize = 10, IsPartiallyTranslated = true, ModuleIds = M1 });

            result.Keys.Select(k => k.ItemId).Should().Equal("p1");
        }

        [Fact]
        public async Task H16_IsPartiallyTranslated_false_adds_no_filter()
        {
            await SeedAsync();

            var result = await _repo.GetAllKeysAsync(new GetKeysRequest { PageSize = 10 });

            result.Keys.Should().HaveCount(3);
        }

        [Fact]
        public async Task H16_the_filter_form_of_bulk_actions_targets_only_flagged_keys()
        {
            await SeedAsync();

            var matching = await _repo.GetMatchingKeyIdsAsync(new GetKeysRequest { IsPartiallyTranslated = true }, 100);

            matching.Ids.Should().BeEquivalentTo(P1P3);
        }

        [Fact]
        public async Task H16_a_cursor_taken_without_the_flag_does_not_page_a_request_with_it()
        {
            await SeedAsync();
            var first = await _repo.GetAllKeysAsync(new GetKeysRequest { PageSize = 1, Cursor = null, IncludeTotalCount = false, SortProperty = "KeyName" });
            first.NextCursor.Should().NotBeNull();

            var act = () => _repo.GetAllKeysAsync(new GetKeysRequest { PageSize = 1, Cursor = first.NextCursor, IsPartiallyTranslated = true, SortProperty = "KeyName" });

            (await act.Should().ThrowAsync<KeyListException>()).Which.ErrorCode.Should().Be(KeyListErrorCodes.CursorMismatch);
        }

        [Fact]
        public async Task Expected_batches_are_recorded_by_upsert_and_read_back_with_the_finished_batches()
        {
            var before = await _repo.SetBulkTranslateExpectedBatchesAsync("op-1", 2);
            before.Done.Should().Be(0);
            before.ExpectedBatches.Should().Be(2);

            var after = await _repo.RecordBulkTranslateBatchAsync("op-1", "b0", true, 1, 0);
            after.Done.Should().Be(1);
            after.ExpectedBatches.Should().Be(2);
            after.Completed.Should().BeFalse();
        }

        [Fact]
        public async Task Expected_batches_set_after_the_batches_finished_reports_them_done()
        {
            await _repo.RecordBulkTranslateBatchAsync("op-2", "b0", true, 0, 0);
            await _repo.RecordBulkTranslateBatchAsync("op-2", "b1", true, 0, 2);

            var progress = await _repo.SetBulkTranslateExpectedBatchesAsync("op-2", 2);

            progress.Done.Should().Be(2);
            progress.NotTranslated.Should().Be(2);
            (await _repo.TryCompleteBulkTranslateAsync("op-2", "claim-a")).Should().BeTrue();
            (await _repo.TryCompleteBulkTranslateAsync("op-2", "claim-b")).Should().BeFalse();
        }

        [Fact]
        public void Progress_without_expected_batches_reads_as_null()
        {
            KeyRepository.ReadBulkTranslateProgress(new BsonDocument("_id", "op")).ExpectedBatches.Should().BeNull();
        }

        // ---- timeline paging clamp and sort allow-list (finding 5, second line of defence) ----

        [Theory]
        [InlineData(1, 10, 0, 10)]
        [InlineData(3, 20, 40, 20)]
        [InlineData(0, 10, 0, 10)]
        [InlineData(-5, 10, 0, 10)]
        [InlineData(1, 0, 0, 10)]
        [InlineData(1, 1000, 0, 100)]
        [InlineData(int.MaxValue, 100, int.MaxValue, 100)]
        public void Timeline_pages_are_clamped(int pageNumber, int pageSize, int skip, int limit)
        {
            KeyTimelineRepository.TimelinePage(pageNumber, pageSize).Should().Be((skip, limit));
        }

        [Theory]
        [InlineData(null, "CreateDate")]
        [InlineData("", "CreateDate")]
        [InlineData("createdate", "CreateDate")]
        [InlineData("LASTUPDATEDATE", "LastUpdateDate")]
        [InlineData("Foo", null)]
        [InlineData("PreviousData.KeyName", null)]
        public void Timeline_sort_names_map_to_stored_fields(string? requested, string? field)
        {
            KeyTimelineRepository.ResolveTimelineSortField(requested).Should().Be(field);
        }
    }
}
