using System;
using System.Linq;
using System.Threading.Tasks;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Blocks.TestSupport;

namespace Configuration.DomainService.Tests.Integration
{
    /// <summary>
    /// blocks-os-net-react#225 against a real MongoDB: the targeted project-default update and the project-wide,
    /// ordered clearing of other marks (C8, C9). The collection is shared with other tests, so every id carries a
    /// per-test tag and the marks this class writes are removed after each test: the clear spans the whole collection.
    /// </summary>
    [Collection(MongoIntegrationCollection.Name)]
    public class MailProjectFallbackRepositoryTests : IAsyncLifetime
    {
        private const string MailCollection = "MailServerConfigurations";
        private readonly MongoIntegrationFixture _fixture;
        private readonly string _tag = Guid.NewGuid().ToString("N");

        public MailProjectFallbackRepositoryTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task DisposeAsync() =>
            _fixture.Collection<BsonDocument>(MailCollection)
                .DeleteManyAsync(Builders<BsonDocument>.Filter.Regex("_id", new BsonRegularExpression($"-{_tag}$")));

        private ConfigurationRepository Repository() =>
            new(_fixture.DbContextProvider, new InMemoryKeyValueStore(), new PassThroughBlocksDataAccess());

        private string Id(string name) => $"{name}-{_tag}";

        private Task InsertAsync(string name, bool? isProjectFallback, DateTime lastUpdated, BsonValue? organizationId = null)
        {
            var document = new BsonDocument
            {
                { "_id", Id(name) },
                { "Name", Id(name) },
                { "Host", "smtp.example.com" },
                { "Port", 587 },
                { "Provisioned", "kept" },
                { "LastUpdatedDate", lastUpdated }
            };
            if (isProjectFallback is { } value)
            {
                document["IsProjectFallback"] = value;
            }
            if (organizationId is not null)
            {
                document["OrganizationId"] = organizationId;
            }
            return _fixture.Collection<BsonDocument>(MailCollection).InsertOneAsync(document);
        }

        private async Task<BsonDocument> RawAsync(string name) =>
            await _fixture.Collection<BsonDocument>(MailCollection).Find(new BsonDocument("_id", Id(name))).SingleAsync();

        private async Task<bool> MarkedAsync(string name)
        {
            var raw = await RawAsync(name);
            return raw.TryGetValue("IsProjectFallback", out var value) && value.AsBoolean;
        }

        // ---------- H2, H3: the targeted update ----------

        [Fact]
        public async Task SetMailProjectFallback_SetsTheMarkAndAuditFieldsOnly()
        {
            var at = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            await InsertAsync("g1", null, at.AddDays(-1));

            (await Repository().SetMailProjectFallbackAsync(Id("g1"), true, at, "admin-1")).Should().BeTrue();

            var raw = await RawAsync("g1");
            raw["IsProjectFallback"].AsBoolean.Should().BeTrue();
            raw["LastUpdatedDate"].ToUniversalTime().Should().Be(at);
            raw["LastUpdatedBy"].AsString.Should().Be("admin-1");
            // Elements the entity doesn't map survive: it is an update, not a replace.
            raw["Provisioned"].AsString.Should().Be("kept");
        }

        [Fact]
        public async Task SetMailProjectFallback_False_ClearsTheMark()
        {
            var at = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            await InsertAsync("g1", true, at.AddDays(-1));

            await Repository().SetMailProjectFallbackAsync(Id("g1"), false, at, "admin-1");

            (await MarkedAsync("g1")).Should().BeFalse();
        }

        [Fact]
        public async Task SetMailProjectFallback_OnAMissingConfiguration_ReportsNothingWritten()
        {
            (await Repository().SetMailProjectFallbackAsync(Id("gone"), true, DateTime.UtcNow, "admin-1")).Should().BeFalse();
        }

        // ---------- C15 ----------

        [Fact]
        public async Task ADocumentWithoutTheElement_ReadsAsNotTheProjectDefault()
        {
            await InsertAsync("old", null, new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));

            var configuration = await Repository().GetMailConfigurationByIdAsync(Id("old"));

            configuration.IsProjectFallback.Should().BeFalse();
        }

        // ---------- H2, C8 ----------

        [Fact]
        public async Task ClearOtherProjectFallbacks_ClearsEveryEarlierMarkAcrossOrganizations()
        {
            var savedAt = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            await InsertAsync("older", true, savedAt.AddMinutes(-5));
            await InsertAsync("older-no-org", true, savedAt.AddMinutes(-5), BsonNull.Value);
            await InsertAsync("other-org", true, savedAt.AddMinutes(-5), $"acme-{_tag}");
            await InsertAsync("kept", true, savedAt, "default");

            await Repository().ClearOtherProjectFallbacksAsync(Id("kept"), savedAt);

            (await MarkedAsync("older")).Should().BeFalse();
            (await MarkedAsync("older-no-org")).Should().BeFalse();
            (await MarkedAsync("other-org")).Should().BeFalse();
            (await MarkedAsync("kept")).Should().BeTrue();
        }

        [Fact]
        public async Task ClearOtherProjectFallbacks_LeavesALaterSaveMarkedAndGivesUpItsOwn()
        {
            var savedAt = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            await InsertAsync("kept", true, savedAt);
            await InsertAsync("newer", true, savedAt.AddSeconds(1));

            await Repository().ClearOtherProjectFallbacksAsync(Id("kept"), savedAt);

            (await MarkedAsync("newer")).Should().BeTrue();
            (await MarkedAsync("kept")).Should().BeFalse();
        }

        [Fact]
        public async Task SettingTwoProjectDefaultsInTurn_LeavesExactlyTheLaterOneMarked()
        {
            var repo = Repository();
            var t1 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            var t2 = t1.AddMilliseconds(10);
            await InsertAsync("first", null, t1.AddDays(-1));
            await InsertAsync("second", null, t1.AddDays(-1));

            await repo.SetMailProjectFallbackAsync(Id("first"), true, t1, "admin-1");
            await repo.ClearOtherProjectFallbacksAsync(Id("first"), t1);
            await repo.SetMailProjectFallbackAsync(Id("second"), true, t2, "admin-1");
            await repo.ClearOtherProjectFallbacksAsync(Id("second"), t2);

            (await MarkedAsync("first")).Should().BeFalse();
            (await MarkedAsync("second")).Should().BeTrue();
        }

        [Fact]
        public async Task ClearOtherProjectFallbacks_WhenASlowerEarlierSetLandsLast_KeepsOnlyTheLatest()
        {
            // B (later stamp) sets and clears before A's mark lands; A then clears and spares B.
            var repo = Repository();
            var tA = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            var tB = tA.AddMilliseconds(5);
            await InsertAsync("race-b", true, tB);
            await repo.ClearOtherProjectFallbacksAsync(Id("race-b"), tB);
            await InsertAsync("race-a", true, tA);
            await repo.ClearOtherProjectFallbacksAsync(Id("race-a"), tA);

            (await MarkedAsync("race-a")).Should().BeFalse();
            (await MarkedAsync("race-b")).Should().BeTrue();
        }

        [Fact]
        public async Task ClearOtherProjectFallbacks_OnATimestampTie_KeepsExactlyOne()
        {
            var repo = Repository();
            var t = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            await InsertAsync("tie-1", true, t);
            await InsertAsync("tie-2", true, t);
            await repo.ClearOtherProjectFallbacksAsync(Id("tie-1"), t.AddTicks(300));
            await repo.ClearOtherProjectFallbacksAsync(Id("tie-2"), t.AddTicks(100));

            var marks = new[] { await MarkedAsync("tie-1"), await MarkedAsync("tie-2") };
            marks.Count(m => m).Should().Be(1);
        }

        [Fact]
        public async Task GetAll_ReturnsTheProjectDefaultMark()
        {
            var at = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
            await InsertAsync("marked", true, at, "default");
            await InsertAsync("plain", null, at, "default");

            var all = await Repository().GetAllMailConfigurationsAsync("default");

            all.Single(c => c.ItemId == Id("marked")).IsProjectFallback.Should().BeTrue();
            all.Single(c => c.ItemId == Id("plain")).IsProjectFallback.Should().BeFalse();
        }
    }
}
