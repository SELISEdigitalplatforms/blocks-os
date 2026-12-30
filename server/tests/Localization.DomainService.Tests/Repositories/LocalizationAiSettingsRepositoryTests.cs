using Blocks.Genesis;
using FluentAssertions;
using Localization.DomainService.Repositories.LocalizationAi;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>
    /// Spec #375 §6.1 against local MongoDB (EphemeralMongo through Blocks.TestSupport, or BLOCKS_TEST_MONGO_URI): one
    /// document per project database, upserted by <c>_id</c>, last write wins (C13).
    /// </summary>
    public sealed class LocalizationAiSettingsRepositoryMongoTests : IDisposable
    {
        private readonly MongoClient _client = new(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
        private readonly string _databaseName = "blocks_ai375_" + Guid.NewGuid().ToString("N");
        private readonly string _otherDatabaseName = "blocks_ai375o_" + Guid.NewGuid().ToString("N");
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly LocalizationAiSettingsRepository _repository;

        public LocalizationAiSettingsRepositoryMongoTests()
        {
            _provider.Setup(x => x.GetDatabase("project-a")).Returns(_client.GetDatabase(_databaseName));
            _provider.Setup(x => x.GetDatabase("project-b")).Returns(_client.GetDatabase(_otherDatabaseName));
            _repository = new LocalizationAiSettingsRepository(new ServiceCollection().AddSingleton(_provider.Object).BuildServiceProvider());
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.DropDatabase(_otherDatabaseName);
            _client.Dispose();
        }

        private IMongoCollection<BsonDocument> Raw(string database) =>
            _client.GetDatabase(database).GetCollection<BsonDocument>("LocalizationAiSettings");

        [Fact]
        public async Task A_project_without_a_document_reads_null()
        {
            (await _repository.FindAsync("project-a", CancellationToken.None)).Should().BeNull();
        }

        [Fact]
        public async Task H3_a_save_writes_the_documented_shape_in_the_projects_own_database()
        {
            var at = new DateTime(2026, 12, 13, 18, 30, 0, DateTimeKind.Utc);

            await _repository.SaveAsync("project-a", "m1", "user-1", at, CancellationToken.None);

            var raw = await Raw(_databaseName).Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
            raw.Names.Should().BeEquivalentTo("_id", "ModelId", "IsSystemModel", "UpdatedBy", "UpdatedDate");
            raw["_id"].AsString.Should().Be("default");
            raw["ModelId"].AsString.Should().Be("m1");
            raw["IsSystemModel"].AsBoolean.Should().BeTrue();
            raw["UpdatedBy"].AsString.Should().Be("user-1");
            raw["UpdatedDate"].ToUniversalTime().Should().Be(at);
            (await Raw(_otherDatabaseName).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0, "C8: only the caller's project");

            var read = await _repository.FindAsync("project-a", CancellationToken.None);
            read!.ModelId.Should().Be("m1");
            read.UpdatedDate.Should().Be(at);
            (await _repository.FindAsync("project-b", CancellationToken.None)).Should().BeNull();
        }

        [Fact]
        public async Task H4_a_second_save_updates_the_one_document_and_can_clear_the_model()
        {
            await _repository.SaveAsync("project-a", "m1", "user-1", DateTime.UtcNow, CancellationToken.None);
            await _repository.SaveAsync("project-a", null, "user-2", DateTime.UtcNow, CancellationToken.None);

            var raw = await Raw(_databaseName).Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
            raw["ModelId"].IsBsonNull.Should().BeTrue();
            raw["UpdatedBy"].AsString.Should().Be("user-2");
        }

        [Fact]
        public async Task Extra_stored_fields_are_ignored_on_read()
        {
            await Raw(_databaseName).InsertOneAsync(new BsonDocument { { "_id", "default" }, { "ModelId", "m1" }, { "Later", 1 } });

            (await _repository.FindAsync("project-a", CancellationToken.None))!.ModelId.Should().Be("m1");
        }

        [Fact]
        public async Task C13_concurrent_saves_never_fail_and_leave_one_document_with_one_of_the_values()
        {
            var saves = Enumerable.Range(0, 16)
                .Select(i => _repository.SaveAsync("project-a", "m" + i, "user-" + i, DateTime.UtcNow, CancellationToken.None));

            await Task.WhenAll(saves);

            var rows = await Raw(_databaseName).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
            rows.Should().ContainSingle();
            rows[0]["ModelId"].AsString.Should().MatchRegex("^m[0-9]+$");
        }
    }

    /// <summary>C13: the duplicate-key race of the upsert is retried as a plain update.</summary>
    public sealed class LocalizationAiSettingsRepositoryRetryTests
    {
        private readonly Mock<IMongoCollection<LocalizationAiProjectSettings>> _collection = new();
        private readonly LocalizationAiSettingsRepository _repository;
        private readonly List<UpdateOptions?> _updates = new();

        public LocalizationAiSettingsRepositoryRetryTests()
        {
            var database = new Mock<IMongoDatabase>();
            database.Setup(x => x.GetCollection<LocalizationAiProjectSettings>("LocalizationAiSettings", It.IsAny<MongoCollectionSettings>()))
                .Returns(_collection.Object);
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(x => x.GetDatabase("project-a")).Returns(database.Object);
            _repository = new LocalizationAiSettingsRepository(new ServiceCollection().AddSingleton(provider.Object).BuildServiceProvider());
        }

        private void Answer(params Exception?[] outcomes)
        {
            var queue = new Queue<Exception?>(outcomes);
            _collection.Setup(x => x.UpdateOneAsync(It.IsAny<FilterDefinition<LocalizationAiProjectSettings>>(),
                    It.IsAny<UpdateDefinition<LocalizationAiProjectSettings>>(), It.IsAny<UpdateOptions?>(), It.IsAny<CancellationToken>()))
                .Returns<FilterDefinition<LocalizationAiProjectSettings>, UpdateDefinition<LocalizationAiProjectSettings>, UpdateOptions?, CancellationToken>(
                    (_, _, options, _) =>
                    {
                        _updates.Add(options);
                        var outcome = queue.Dequeue();
                        return outcome == null
                            ? Task.FromResult<UpdateResult>(new UpdateResult.Acknowledged(1, 1, null))
                            : Task.FromException<UpdateResult>(outcome);
                    });
        }

        [Fact]
        public async Task A_duplicate_key_on_the_upsert_is_retried_once_without_upsert()
        {
            Answer(MongoExceptionFactory.DuplicateKeyWrite(), null);

            await _repository.SaveAsync("project-a", "m1", "u", DateTime.UtcNow, CancellationToken.None);

            _updates.Should().HaveCount(2);
            _updates[0]!.IsUpsert.Should().BeTrue();
            (_updates[1]?.IsUpsert ?? false).Should().BeFalse();
        }

        [Fact]
        public async Task Other_write_errors_are_thrown()
        {
            Answer(MongoExceptionFactory.ImmutableIdWrite());

            await _repository.Invoking(r => r.SaveAsync("project-a", "m1", "u", DateTime.UtcNow, CancellationToken.None))
                .Should().ThrowAsync<MongoWriteException>();
            _updates.Should().ContainSingle();
        }
    }
}
