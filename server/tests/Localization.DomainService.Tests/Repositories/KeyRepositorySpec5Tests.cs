using Blocks.Genesis;
using Localization.DomainService.Repositories;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using Moq;
using Xunit;
using Localization.DomainService.Tests.Shared;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>SPEC5 repository contracts that a mocked collection can show: the page query, progress reading, the claim and the TTL index.</summary>
    public class KeyRepositorySpec5Tests
    {
        private readonly Mock<IDbContextProvider> _dbContextProvider = new();
        private readonly Mock<IMongoDatabase> _database = new();
        private readonly Mock<IMongoCollection<BlocksLanguageKey>> _keys = new();
        private readonly Mock<IMongoCollection<BsonDocument>> _progress = new();
        private readonly KeyRepository _repo;

        private sealed class CapturingLogger : ILogger<KeyRepository>
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (Entries) Entries.Add((logLevel, formatter(state, exception)));
            }
        }

        private readonly CapturingLogger _logger = new();

        public KeyRepositorySpec5Tests()
        {
            TestBlocksContext.Set("spec5-unit-" + Guid.NewGuid().ToString("N"));
            _dbContextProvider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database.Object);
            _database.Setup(x => x.GetCollection<BlocksLanguageKey>(It.IsAny<string>(), null)).Returns(_keys.Object);
            _database.Setup(x => x.GetCollection<BsonDocument>("BulkTranslateProgress", null)).Returns(_progress.Object);
            _repo = new KeyRepository(_dbContextProvider.Object, _logger);
        }

        private static string Render(FilterDefinition<BlocksLanguageKey> filter) =>
            filter.Render(new RenderArgs<BlocksLanguageKey>(BsonSerializer.SerializerRegistry.GetSerializer<BlocksLanguageKey>(), BsonSerializer.SerializerRegistry)).ToJson();

        private static string Render(FilterDefinition<BsonDocument> filter) =>
            filter.Render(new RenderArgs<BsonDocument>(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry)).ToJson();

        // ---- H2, H4: the keyset page query ----

        [Theory]
        [InlineData(null, null, "{ }")]
        [InlineData("k9", null, "{ _id: { $gt: 'k9' } }")]
        [InlineData(null, "m1", "{ ModuleId: 'm1' }")]
        [InlineData("k9", "m1", "{ ModuleId: 'm1', _id: { $gt: 'k9' } }")]
        public void H2_H4_the_page_filter_is_the_module_and_the_id_after_the_cursor(string? after, string? moduleId, string expected)
        {
            Render(KeyRepository.BuildUilmResourceKeysAfterFilter(after, moduleId)).Should().Be(BsonDocument.Parse(expected).ToJson());
        }

        [Fact]
        public async Task H2_the_page_is_sorted_by_id_ascending_and_limited_to_the_size_with_full_documents()
        {
            FilterDefinition<BlocksLanguageKey>? filter = null;
            FindOptions<BlocksLanguageKey, BlocksLanguageKey>? options = null;
            var cursor = MockCursorHelper.CreateCursor(new List<BlocksLanguageKey> { new() { ItemId = "k10" } });
            _keys.Setup(x => x.FindAsync(It.IsAny<FilterDefinition<BlocksLanguageKey>>(), It.IsAny<FindOptions<BlocksLanguageKey, BlocksLanguageKey>>(), It.IsAny<CancellationToken>()))
                .Callback<FilterDefinition<BlocksLanguageKey>, FindOptions<BlocksLanguageKey, BlocksLanguageKey>, CancellationToken>((f, o, _) => { filter = f; options = o; })
                .ReturnsAsync(cursor.Object);

            var page = await _repo.GetUilmResourceKeysAfterAsync("k9", 1000, "m1");

            page.Select(k => k.ItemId).Should().Equal("k10");
            Render(filter!).Should().Be(BsonDocument.Parse("{ ModuleId: 'm1', _id: { $gt: 'k9' } }").ToJson());
            options!.Limit.Should().Be(1000);
            options.Skip.Should().BeNull();
            options.Projection.Should().BeNull();
            options.Sort.Render(new RenderArgs<BlocksLanguageKey>(BsonSerializer.SerializerRegistry.GetSerializer<BlocksLanguageKey>(), BsonSerializer.SerializerRegistry))
                .ToJson().Should().Be(BsonDocument.Parse("{ _id: 1 }").ToJson());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(1001)]
        public async Task The_page_size_must_be_between_1_and_1000(int size)
        {
            var act = () => _repo.GetUilmResourceKeysAfterAsync(null, size, null);

            await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
            _keys.VerifyNoOtherCalls();
        }

        // ---- §6: reading progress ----

        [Fact]
        public void Progress_counts_one_per_batch_entry_with_the_latest_outcome()
        {
            var doc = BsonDocument.Parse("{ _id: 'op', Batches: { b0: { Succeeded: true }, b1: { Succeeded: false }, b2: { Succeeded: true } } }");

            KeyRepository.ReadBulkTranslateProgress(doc).Should().Be(new BulkTranslateProgress(3, 1, false));
        }

        [Fact]
        public void Progress_adds_legacy_integer_counters_and_reports_a_claimed_completion()
        {
            var doc = BsonDocument.Parse("{ _id: 'op', Done: 2, Failed: 1, Batches: { b2: { Succeeded: false } }, CompletedAt: ISODate('2026-11-24T00:00:00Z') }");

            KeyRepository.ReadBulkTranslateProgress(doc).Should().Be(new BulkTranslateProgress(3, 2, true));
        }

        [Theory]
        [InlineData("")]
        [InlineData("b.1")]
        [InlineData("$b1")]
        public async Task An_invalid_batch_id_is_rejected_before_any_write(string batchId)
        {
            var act = () => _repo.RecordBulkTranslateBatchAsync("op-1", batchId, true, 0, 0);

            await act.Should().ThrowAsync<ArgumentException>();
            _progress.Verify(x => x.FindOneAndUpdateAsync(It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<UpdateDefinition<BsonDocument>>(),
                It.IsAny<FindOneAndUpdateOptions<BsonDocument, BsonDocument>>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        // ---- C8: the completion claim ----

        [Fact]
        public async Task C8_the_completion_claim_sets_CompletedAt_and_CompletedBy_only_while_CompletedAt_is_unset()
        {
            FilterDefinition<BsonDocument>? filter = null;
            UpdateDefinition<BsonDocument>? update = null;
            _progress.Setup(x => x.UpdateOneAsync(It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<UpdateDefinition<BsonDocument>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
                .Callback<FilterDefinition<BsonDocument>, UpdateDefinition<BsonDocument>, UpdateOptions, CancellationToken>((f, u, _, _) => { filter = f; update = u; })
                .ReturnsAsync(new UpdateResult.Acknowledged(1, 1, null));

            (await _repo.TryCompleteBulkTranslateAsync("op-1", "claim-a")).Should().BeTrue();

            Render(filter!).Should().Be(BsonDocument.Parse("{ _id: 'op-1', CompletedAt: { $exists: false } }").ToJson());
            var set = update!.Render(new RenderArgs<BsonDocument>(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry)).AsBsonDocument["$set"].AsBsonDocument;
            set["CompletedBy"].AsString.Should().Be("claim-a");
            set["CompletedAt"].BsonType.Should().Be(BsonType.DateTime);
            _progress.Verify(x => x.CountDocumentsAsync(It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<CountOptions>(), It.IsAny<CancellationToken>()), Times.Never,
                "the extra read happens only when nothing was modified");
        }

        [Theory]
        [InlineData(1, true)]
        [InlineData(0, false)]
        public async Task C8_an_unmodified_claim_succeeds_only_when_the_stored_CompletedBy_is_this_claim_id(long ownClaims, bool expected)
        {
            FilterDefinition<BsonDocument>? read = null;
            _progress.Setup(x => x.UpdateOneAsync(It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<UpdateDefinition<BsonDocument>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UpdateResult.Acknowledged(1, 0, null));
            _progress.Setup(x => x.CountDocumentsAsync(It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<CountOptions>(), It.IsAny<CancellationToken>()))
                .Callback<FilterDefinition<BsonDocument>, CountOptions, CancellationToken>((f, _, _) => read = f)
                .ReturnsAsync(ownClaims);

            (await _repo.TryCompleteBulkTranslateAsync("op-1", "claim-a")).Should().Be(expected);

            Render(read!).Should().Be(BsonDocument.Parse("{ _id: 'op-1', CompletedBy: 'claim-a' }").ToJson());
        }

        [Fact]
        public void The_key_indexes_include_ModuleId_then_id_for_module_scoped_Translate_All_paging()
        {
            var model = KeyIndexInitializer.Indexes.Should().ContainSingle(m => m.Options.Name == "ix_keys_moduleid_id").Subject;
            model.Keys.Render(new RenderArgs<Localization.DomainService.Services.Key>(BsonSerializer.SerializerRegistry.GetSerializer<Localization.DomainService.Services.Key>(), BsonSerializer.SerializerRegistry))
                .ToJson().Should().Be(BsonDocument.Parse("{ ModuleId: 1, _id: 1 }").ToJson());
        }

        // ---- H12, C12: the TTL index ----

        [Fact]
        public void H12_the_TTL_index_is_CreateDate_ttl_with_7_days()
        {
            var model = BulkTranslateProgressIndexInitializer.Indexes.Should().ContainSingle().Subject;
            model.Options.Name.Should().Be("CreateDate_ttl");
            model.Options.ExpireAfter.Should().Be(TimeSpan.FromDays(7));
            model.Keys.Render(new RenderArgs<BsonDocument>(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry))
                .ToJson().Should().Be(BsonDocument.Parse("{ CreateDate: 1 }").ToJson());
        }

        [Fact]
        public async Task C12_when_the_TTL_index_cannot_be_created_a_warning_is_logged_and_the_batch_is_still_recorded()
        {
            var tenant = "spec5-ttl-fail-" + Guid.NewGuid().ToString("N");
            TestBlocksContext.Set(tenant);
            var indexes = new Mock<IMongoIndexManager<BsonDocument>>();
            indexes.Setup(x => x.ListAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("index down"));
            _progress.SetupGet(x => x.Indexes).Returns(indexes.Object);
            _progress.Setup(x => x.FindOneAndUpdateAsync(It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<UpdateDefinition<BsonDocument>>(),
                    It.IsAny<FindOneAndUpdateOptions<BsonDocument, BsonDocument>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(BsonDocument.Parse("{ _id: 'op-1', Batches: { b0: { Succeeded: true } } }"));

            var progress = await _repo.RecordBulkTranslateBatchAsync("op-1", "b0", true, 0, 0);
            await BulkTranslateProgressIndexInitializer.EnsureStarted(tenant, _progress.Object, _logger);

            progress.Should().Be(new BulkTranslateProgress(1, 0, false));
            lock (_logger.Entries)
            {
                _logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("BulkTranslateProgress") && e.Message.Contains(tenant));
            }
        }

        [Theory]
        [InlineData(null)]
        [InlineData(3600)]
        public async Task An_existing_CreateDate_index_without_the_7_day_TTL_is_kept_and_logged(int? expireAfterSeconds)
        {
            var existing = new BsonDocument { { "name", "CreateDate_1" }, { "key", new BsonDocument("CreateDate", 1) } };
            if (expireAfterSeconds.HasValue) existing["expireAfterSeconds"] = expireAfterSeconds.Value;
            var indexes = new Mock<IMongoIndexManager<BsonDocument>>();
            indexes.Setup(x => x.ListAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => MockCursorHelper.CreateCursor(new List<BsonDocument> { existing }).Object);
            _progress.SetupGet(x => x.Indexes).Returns(indexes.Object);

            (await BulkTranslateProgressIndexInitializer.EnsureAsync("spec5-ttl-check", _progress.Object, _logger)).Should().BeTrue();

            indexes.Verify(x => x.CreateManyAsync(It.IsAny<IEnumerable<CreateIndexModel<BsonDocument>>>(), It.IsAny<CancellationToken>()), Times.Never);
            indexes.Verify(x => x.DropOneAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("spec5-ttl-check") && e.Message.Contains("expireAfterSeconds"));
        }
    }
}
