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
    /// blocks-os-net-react#226 against a real MongoDB: the three targeted DefaultForOrganizationIds updates of
    /// Mail/SetOrganizationDefaults (H3, H4, C12). Every id, organization ids included, carries a per-test tag, and
    /// the documents are removed after each test, because the pull from other lists spans the whole collection.
    /// </summary>
    [Collection(MongoIntegrationCollection.Name)]
    public class MailOrganizationDefaultsRepositoryTests : IAsyncLifetime
    {
        private const string MailCollection = "MailServerConfigurations";
        private const string Field = "DefaultForOrganizationIds";
        private readonly MongoIntegrationFixture _fixture;
        private readonly string _tag = Guid.NewGuid().ToString("N");

        public MailOrganizationDefaultsRepositoryTests(MongoIntegrationFixture fixture)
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

        private string[] Orgs(params string[] names) => names.Select(Id).ToArray();

        private Task InsertAsync(string name, string[]? defaultFor, BsonValue? organizationId = null)
        {
            var document = new BsonDocument
            {
                { "_id", Id(name) },
                { "Name", Id(name) },
                { "Host", "smtp.example.com" },
                { "Port", 587 },
                { "Provisioned", "kept" },
                { "LastUpdatedDate", new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc) }
            };
            if (defaultFor is not null)
            {
                document[Field] = new BsonArray(defaultFor);
            }
            if (organizationId is not null)
            {
                document["OrganizationId"] = organizationId;
            }
            return _fixture.Collection<BsonDocument>(MailCollection).InsertOneAsync(document);
        }

        private async Task<BsonDocument> RawAsync(string name) =>
            await _fixture.Collection<BsonDocument>(MailCollection).Find(new BsonDocument("_id", Id(name))).SingleAsync();

        private async Task<string[]?> ListAsync(string name)
        {
            var raw = await RawAsync(name);
            return raw.TryGetValue(Field, out var value) ? value.AsBsonArray.Select(v => v.AsString).ToArray() : null;
        }

        // ---------- H3: move between lists, pull from others first ----------

        [Fact]
        public async Task PullFromOthers_RemovesTheIdsFromEveryOtherDefaultOrganizationListOnly()
        {
            await InsertAsync("g2", Orgs("acme", "globex"), "default");
            await InsertAsync("g3", Orgs("globex"));
            await InsertAsync("g4", Orgs("globex", "initech"), "");
            // Another organization's configuration never carries a list; its field is left alone all the same.
            await InsertAsync("a1", Orgs("globex"), "acme");

            await Repository().PullMailOrganizationDefaultsFromOthersAsync(Id("g3"), Orgs("globex"));

            (await ListAsync("g2")).Should().Equal(Orgs("acme"));
            (await ListAsync("g3")).Should().Equal(Orgs("globex"));
            (await ListAsync("g4")).Should().Equal(Orgs("initech"));
            (await ListAsync("a1")).Should().Equal(Orgs("globex"));
        }

        [Fact]
        public async Task Add_AddsWithoutDuplicatesAndStampsTheAuditFieldsOnly()
        {
            var at = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            await InsertAsync("g3", Orgs("acme"));

            (await Repository().AddMailOrganizationDefaultsAsync(Id("g3"), Orgs("acme", "globex"), at, "admin-1")).Should().BeTrue();

            var raw = await RawAsync("g3");
            (await ListAsync("g3")).Should().Equal(Orgs("acme", "globex"));
            raw["LastUpdatedDate"].ToUniversalTime().Should().Be(at);
            raw["LastUpdatedBy"].AsString.Should().Be("admin-1");
            raw["Provisioned"].AsString.Should().Be("kept");
        }

        [Fact]
        public async Task Add_WithNoIdsOnADocumentWithoutAList_StoresAnEmptyList()
        {
            await InsertAsync("g3", null);

            (await Repository().AddMailOrganizationDefaultsAsync(Id("g3"), Array.Empty<string>(), DateTime.UtcNow, "admin-1")).Should().BeTrue();

            (await ListAsync("g3")).Should().BeEmpty();
        }

        [Fact]
        public async Task Add_ToAMissingConfiguration_MatchesNothing()
        {
            (await Repository().AddMailOrganizationDefaultsAsync(Id("missing"), Orgs("acme"), DateTime.UtcNow, "admin-1")).Should().BeFalse();
        }

        // ---------- H4 ----------

        [Fact]
        public async Task PullFromTarget_RemovesOnlyFromThatConfiguration()
        {
            await InsertAsync("g2", Orgs("acme", "globex", "old-org"));
            await InsertAsync("g3", Orgs("acme"));

            await Repository().PullMailOrganizationDefaultsAsync(Id("g2"), Orgs("acme", "old-org"));

            (await ListAsync("g2")).Should().Equal(Orgs("globex"));
            (await ListAsync("g3")).Should().Equal(Orgs("acme"));
        }

        [Fact]
        public async Task PullFromTarget_OnADocumentWithoutAList_ChangesNothing()
        {
            await InsertAsync("g2", null);

            await Repository().PullMailOrganizationDefaultsAsync(Id("g2"), Orgs("acme"));

            (await ListAsync("g2")).Should().BeNull();
        }

        // ---------- C12: the three writes in order, then the same request again ----------

        [Fact]
        public async Task TheWritesInOrder_MoveAnOrganization_AndARetryReachesTheSameState()
        {
            await InsertAsync("g2", Orgs("globex", "acme"));
            await InsertAsync("g3", Orgs("old-org"));
            var repository = Repository();

            async Task RunAsync()
            {
                await repository.PullMailOrganizationDefaultsFromOthersAsync(Id("g3"), Orgs("globex"));
                await repository.AddMailOrganizationDefaultsAsync(Id("g3"), Orgs("globex"), DateTime.UtcNow, "admin-1");
                await repository.PullMailOrganizationDefaultsAsync(Id("g3"), Orgs("old-org"));
            }

            await RunAsync();
            (await ListAsync("g2")).Should().Equal(Orgs("acme"));
            (await ListAsync("g3")).Should().Equal(Orgs("globex"));

            await RunAsync();
            (await ListAsync("g2")).Should().Equal(Orgs("acme"));
            (await ListAsync("g3")).Should().Equal(Orgs("globex"));
        }

        [Fact]
        public async Task AFailureAfterThePullFromOthers_LeavesTheOrganizationOnNoList_AndTheRetryFinishes()
        {
            await InsertAsync("g2", Orgs("globex"));
            await InsertAsync("g3", null);
            var repository = Repository();

            // The first attempt stops after its first write.
            await repository.PullMailOrganizationDefaultsFromOthersAsync(Id("g3"), Orgs("globex"));
            (await ListAsync("g2")).Should().BeEmpty();
            (await ListAsync("g3")).Should().BeNull();

            await repository.PullMailOrganizationDefaultsFromOthersAsync(Id("g3"), Orgs("globex"));
            await repository.AddMailOrganizationDefaultsAsync(Id("g3"), Orgs("globex"), DateTime.UtcNow, "admin-1");
            (await ListAsync("g3")).Should().Equal(Orgs("globex"));
        }

        // ---------- data access gates: a loose mock answers every edit filter with null, i.e. denied ----------

        [Fact]
        public async Task ADeniedUpdate_Throws()
        {
            await InsertAsync("g2", Orgs("acme"));
            var denying = new ConfigurationRepository(_fixture.DbContextProvider, new InMemoryKeyValueStore(), new Moq.Mock<Blocks.DataAccess.IBlocksDataAccess>().Object);

            await FluentActions.Awaiting(() => denying.PullMailOrganizationDefaultsAsync(Id("g2"), Orgs("acme")))
                .Should().ThrowAsync<UnauthorizedAccessException>();
            (await ListAsync("g2")).Should().Equal(Orgs("acme"));
        }
    }
}
