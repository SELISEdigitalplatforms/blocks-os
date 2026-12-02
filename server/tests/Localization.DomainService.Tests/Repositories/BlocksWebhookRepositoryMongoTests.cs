using Blocks.Genesis;
using Blocks.TestSupport;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.DTOs;
using Localization.DomainService.Shared.Entities;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit;
using TestBlocksContext = Localization.DomainService.Tests.Shared.TestBlocksContext;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>
    /// SPEC9 against real MongoDB (EphemeralMongo through Blocks.TestSupport, or BLOCKS_TEST_MONGO_URI): the effective
    /// webhook row (earliest CreateDate, then smallest _id), saves that update it by _id, and tenant isolation.
    /// </summary>
    public sealed class BlocksWebhookRepositoryMongoTests : IDisposable
    {
        private const string _collection = "BlocksWebhooks";

        private readonly MongoClient _client;
        private readonly string _tenantA = "spec9-a-" + Guid.NewGuid().ToString("N");
        private readonly string _tenantB = "spec9-b-" + Guid.NewGuid().ToString("N");
        private readonly string _databaseA = "blocks_spec9_a_" + Guid.NewGuid().ToString("N")[..12];
        private readonly string _databaseB = "blocks_spec9_b_" + Guid.NewGuid().ToString("N")[..12];
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly RecordingLogger<WebHookService> _logger = new();

        public BlocksWebhookRepositoryMongoTests()
        {
            _client = new MongoClient(MongoIntegrationFixture.ConnectionString);
            _provider.Setup(p => p.GetDatabase(_tenantA)).Returns(_client.GetDatabase(_databaseA));
            _provider.Setup(p => p.GetDatabase(_tenantB)).Returns(_client.GetDatabase(_databaseB));
            TestBlocksContext.Set(_tenantA);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseA);
            _client.DropDatabase(_databaseB);
            _client.Dispose();
        }

        private BlocksWebhookRepository Repository() => new(_provider.Object);

        private WebHookService Service() => new(Repository(), Mock.Of<IHttpHelperServices>(), _logger);

        private IMongoCollection<BlocksWebhook> Rows(string database) => _client.GetDatabase(database).GetCollection<BlocksWebhook>(_collection);

        private static BlocksWebhook Row(string id, DateTime created, string url, string secret = "fake-secret-1") => new()
        {
            ItemId = id,
            CreateDate = created,
            LastUpdateDate = created,
            Url = url,
            ContentType = "application/json",
            BlocksWebhookSecret = new BlocksWebhookSecret { HeaderKey = "X-Hook-Secret", Secret = secret },
        };

        private static DateTime Utc(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

        private static SaveWebhookRequest Save(string url, string? secret = WebhookConfigResponse.Mask, string? itemId = null) => new()
        {
            ItemId = itemId,
            Url = url,
            ContentType = "application/json",
            BlocksWebhookSecret = new SaveWebhookSecret { HeaderKey = "X-Hook-Secret", Secret = secret },
        };

        [Fact]
        public async Task GetEffectiveAsync_ReturnsTheEarliestCreatedRow_AndFlagsDuplicates()
        {
            // Inserted newest first, so natural order would pick the wrong row.
            await Rows(_databaseA).InsertManyAsync([
                Row("w2", Utc(2025, 5, 1), "https://b.example.com"),
                Row("w1", Utc(2025, 1, 1), "https://a.example.com"),
            ]);

            var (effective, hasDuplicates) = await Repository().GetEffectiveAsync();

            effective!.ItemId.Should().Be("w1");
            effective.Url.Should().Be("https://a.example.com");
            hasDuplicates.Should().BeTrue();
        }

        [Fact]
        public async Task GetEffectiveAsync_SameCreateDate_TheSmallestIdWins()
        {
            var created = Utc(2025, 1, 1);
            await Rows(_databaseA).InsertManyAsync([
                Row("b-row", created, "https://b.example.com"),
                Row("a-row", created, "https://a.example.com"),
            ]);

            (await Repository().GetEffectiveAsync()).Effective!.ItemId.Should().Be("a-row");
        }

        [Fact]
        public async Task GetEffectiveAsync_OneRow_HasNoDuplicates_AndNoRowsIsNull()
        {
            (await Repository().GetEffectiveAsync()).Should().Be(((BlocksWebhook?)null, false));

            await Rows(_databaseA).InsertOneAsync(Row("w1", Utc(2025, 1, 1), "https://a.example.com"));

            var (effective, hasDuplicates) = await Repository().GetEffectiveAsync();
            effective!.ItemId.Should().Be("w1");
            hasDuplicates.Should().BeFalse();
        }

        [Fact]
        public async Task Save_WithTheItemIdOfANonEffectiveRow_UpdatesOnlyTheEffectiveRow()
        {
            await Rows(_databaseA).InsertManyAsync([
                Row("w1", Utc(2025, 1, 1), "https://a.example.com", "fake-secret-1"),
                Row("w2", Utc(2025, 5, 1), "https://b.example.com", "fake-secret-2"),
            ]);

            var response = await Service().SaveWebhookAsync(Save("https://a.example.com/v2", itemId: "w2"));

            response.Success.Should().BeTrue();
            var rows = (await Rows(_databaseA).Find(FilterDefinition<BlocksWebhook>.Empty).ToListAsync()).ToDictionary(r => r.ItemId);
            rows.Should().HaveCount(2);
            rows["w1"].Url.Should().Be("https://a.example.com/v2");
            rows["w1"].BlocksWebhookSecret.Secret.Should().Be("fake-secret-1");
            rows["w1"].CreateDate.Should().Be(Utc(2025, 1, 1));
            rows["w1"].LastUpdateDate.Should().BeAfter(Utc(2025, 1, 1));
            rows["w2"].Url.Should().Be("https://b.example.com");
            rows["w2"].BlocksWebhookSecret.Secret.Should().Be("fake-secret-2");
            rows["w2"].LastUpdateDate.Should().Be(Utc(2025, 5, 1));
            _logger.Entries.Should().Contain(e => e.Message == "Tenant has more than one webhook row; using the oldest (w1)");
        }

        [Fact]
        public async Task Save_WithUnknownOrNoItemId_NeverAddsARow()
        {
            await Rows(_databaseA).InsertOneAsync(Row("w1", Utc(2025, 1, 1), "https://a.example.com"));

            (await Service().SaveWebhookAsync(Save("https://a.example.com/v2", itemId: "unknown"))).Success.Should().BeTrue();
            (await Service().SaveWebhookAsync(Save("https://a.example.com/v3", secret: "new-secret-2"))).Success.Should().BeTrue();

            var rows = await Rows(_databaseA).Find(FilterDefinition<BlocksWebhook>.Empty).ToListAsync();
            rows.Should().ContainSingle();
            rows[0].ItemId.Should().Be("w1");
            rows[0].Url.Should().Be("https://a.example.com/v3");
            rows[0].BlocksWebhookSecret.Secret.Should().Be("new-secret-2");
        }

        [Fact]
        public async Task FirstSave_InsertsOneRow_WithUtcDates_AndWithoutASecretNothingIsWritten()
        {
            var refused = await Service().SaveWebhookAsync(Save("https://a.example.com"));
            refused.ErrorMessage.Should().Be("Webhook secret is required.");
            (await Rows(_databaseA).CountDocumentsAsync(FilterDefinition<BlocksWebhook>.Empty)).Should().Be(0);

            var before = DateTime.UtcNow.AddSeconds(-1);
            (await Service().SaveWebhookAsync(Save("https://a.example.com", secret: "fake-secret-123"))).Success.Should().BeTrue();

            var row = await Rows(_databaseA).Find(FilterDefinition<BlocksWebhook>.Empty).SingleAsync();
            row.CreateDate.Should().BeAfter(before);
            row.LastUpdateDate.Should().Be(row.CreateDate);
            var raw = await _client.GetDatabase(_databaseA).GetCollection<BsonDocument>(_collection).Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
            raw["CreateDate"].BsonType.Should().Be(BsonType.DateTime);
        }

        [Fact]
        public async Task ConcurrentFirstSaves_ThatBothInsert_StillReadOneRowDeterministically()
        {
            // Two first saves that both saw an empty tenant: each inserted its row (C6).
            await Rows(_databaseA).InsertManyAsync([
                Row("x-second", Utc(2025, 1, 1), "https://b.example.com"),
                Row("a-first", Utc(2025, 1, 1), "https://a.example.com"),
            ]);

            for (var i = 0; i < 3; i++)
            {
                (await Service().GetWebhookAsync())!.ItemId.Should().Be("a-first");
            }
        }

        [Fact]
        public async Task ReadsAndWrites_StayInTheCallersTenantDatabase()
        {
            await Rows(_databaseB).InsertOneAsync(Row("b1", Utc(2025, 1, 1), "https://tenant-b.example.com"));

            (await Service().GetWebhookAsync()).Should().BeNull("tenant A has no webhook");
            (await Service().SaveWebhookAsync(Save("https://tenant-a.example.com", secret: "fake-secret-a"))).Success.Should().BeTrue();

            (await Rows(_databaseA).Find(FilterDefinition<BlocksWebhook>.Empty).SingleAsync()).Url.Should().Be("https://tenant-a.example.com");
            var b = await Rows(_databaseB).Find(FilterDefinition<BlocksWebhook>.Empty).SingleAsync();
            b.ItemId.Should().Be("b1");
            b.Url.Should().Be("https://tenant-b.example.com");
        }
    }
}
