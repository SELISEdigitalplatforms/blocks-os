using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.Events;
using Functions.DomainService.Repositories;
using Functions.DomainService.Utils;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Functions.DomainService.Tests
{
    /// <summary>
    /// The old functions' trigger events as the one-time move reads them, against a real MongoDB: a draft row, a row
    /// written before the Actions switch existed, and a missing row. Needs a local MongoDB:
    /// <c>BLOCKS_FUNCTIONS_TEST_MONGO</c> (default <c>mongodb://localhost:27017</c>); each run drops its own database.
    /// </summary>
    public sealed class FunctionEventSettingsRepositoryMongoTests : IDisposable
    {
        private const string Tenant = "tenant-actions-switch";
        private const string Action = "iam.user.signed_up";

        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_fn_actions_" + Guid.NewGuid().ToString("N");
        private readonly IMongoCollection<FunctionEventSettingsEntity> _collection;
        private readonly FunctionEventSettingsRepository _repository;

        public FunctionEventSettingsRepositoryMongoTests()
        {
            var url = Environment.GetEnvironmentVariable("BLOCKS_FUNCTIONS_TEST_MONGO") ?? Blocks.TestSupport.MongoIntegrationFixture.ConnectionString;
            _client = new MongoClient(url);
            _collection = _client.GetDatabase(_databaseName)
                .GetCollection<FunctionEventSettingsEntity>(FunctionsConstants.FunctionEventSettingsCollection);

            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetCollection<FunctionEventSettingsEntity>(It.IsAny<string>(), It.IsAny<string>())).Returns(_collection);
            _repository = new FunctionEventSettingsRepository(provider.Object);
        }

        public void Dispose() => _client.DropDatabase(_databaseName);

        private Task InsertAsync(string functionId, string? versionId, BsonValue? actionsEnabled)
        {
            var doc = new BsonDocument
            {
                { "_id", FunctionEventSettingsEntity.IdFor(functionId, versionId) },
                { "FunctionId", functionId },
                { "VersionId", versionId is null ? BsonNull.Value : versionId },
                { "TriggerEvents", new BsonArray { Action } },
            };
            if (actionsEnabled is not null) doc["ActionsEnabled"] = actionsEnabled;
            return _client.GetDatabase(_databaseName).GetCollection<BsonDocument>(FunctionsConstants.FunctionEventSettingsCollection).InsertOneAsync(doc);
        }

        [Fact]
        public async Task The_draft_row_is_read_when_no_version_is_given()
        {
            await InsertAsync("fn-1", null, false);
            await InsertAsync("fn-1", "fn-1-v1", true);

            var row = await _repository.GetAsync(Tenant, "fn-1", null);

            row!.VersionId.Should().BeNull();
            row.TriggerEvents.Should().Equal(Action);
            row.ActionsEnabled.Should().BeFalse();
            row.ActiveTrigger.Should().BeNull();
        }

        [Fact]
        public async Task A_row_written_before_the_switch_existed_counts_as_on()
        {
            await InsertAsync("fn-old", "fn-old-v1", null);

            var row = await _repository.GetAsync(Tenant, "fn-old", "fn-old-v1");

            row!.ActionsEnabled.Should().BeNull();
            row.ActiveTrigger.Should().Be(Action);
        }

        [Fact]
        public async Task A_missing_row_or_blank_id_reads_as_null()
        {
            (await _repository.GetAsync(Tenant, "fn-none", null)).Should().BeNull();
            (await _repository.GetAsync(Tenant, " ", null)).Should().BeNull();
        }
    }
}
