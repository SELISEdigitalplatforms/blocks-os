using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit;
using Localization.DomainService.Tests.Shared;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>
    /// SPEC2 language integrity against real MongoDB (EphemeralMongo through Blocks.TestSupport, or BLOCKS_TEST_MONGO_URI):
    /// the unique indexes, their skip-and-retry behaviour, and the concurrency guarantees they provide.
    /// </summary>
    public sealed class LanguageRepositoryMongoIntegrationTests : IDisposable
    {
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec2_lang_" + Guid.NewGuid().ToString("N");
        private readonly string _tenantId = "spec2-tenant-" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly IMongoCollection<BlocksLanguage> _languages;
        private readonly IMongoCollection<BsonDocument> _raw;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly Mock<IActionPublisher> _actions = new();

        public LanguageRepositoryMongoIntegrationTests()
        {
            TestBlocksContext.Set(_tenantId);
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            _languages = _database.GetCollection<BlocksLanguage>("BlocksLanguages");
            _raw = _database.GetCollection<BsonDocument>("BlocksLanguages");
            _provider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database);
            _actions.Setup(a => a.PublishAsync(It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private LanguageRepository Repo() => new(_provider.Object, NullLogger<LanguageRepository>.Instance);

        private LanguageManagementService Service() => new(
            new LanguageValidator(), NullLogger<LanguageManagementService>.Instance, Repo(), _actions.Object);

        private static BlocksLanguage Row(string id, string name, string code, bool isDefault = false) => new()
        {
            ItemId = id,
            LanguageName = name,
            LanguageCode = code,
            IsDefault = isDefault,
            CreateDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            LastUpdateDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };

        private async Task<Dictionary<string, BsonDocument>> IndexesAsync()
        {
            using var cursor = await _raw.Indexes.ListAsync();
            return (await cursor.ToListAsync()).ToDictionary(i => i["name"].AsString);
        }

        private Task<long> DefaultCountAsync() => _languages.CountDocumentsAsync(l => l.IsDefault);

        // ---- H9: index creation and options ----

        [Fact]
        public async Task EnsureIndexes_CreatesTheThreeUniqueIndexes_WithTheSpecOptions()
        {
            (await Repo().EnsureIndexesAsync()).Should().BeTrue();

            var indexes = await IndexesAsync();
            var code = indexes[LanguageIndexInitializer.CodeIndexName];
            code["key"].AsBsonDocument.ToJson().Should().Be(new BsonDocument("LanguageCode", 1).ToJson());
            code["unique"].ToBoolean().Should().BeTrue();
            code["collation"]["locale"].AsString.Should().Be("en");
            code["collation"]["strength"].ToInt32().Should().Be(2);
            code["partialFilterExpression"].AsBsonDocument.ToJson().Should().Be(BsonDocument.Parse("{ LanguageCode: { $type: 'string' } }").ToJson());

            var name = indexes[LanguageIndexInitializer.NameIndexName];
            name["unique"].ToBoolean().Should().BeTrue();
            name["collation"]["strength"].ToInt32().Should().Be(2);
            name["partialFilterExpression"].AsBsonDocument.ToJson().Should().Be(BsonDocument.Parse("{ LanguageName: { $type: 'string' } }").ToJson());

            var isDefault = indexes[LanguageIndexInitializer.DefaultIndexName];
            isDefault["key"].AsBsonDocument.ToJson().Should().Be(new BsonDocument("IsDefault", 1).ToJson());
            isDefault["unique"].ToBoolean().Should().BeTrue();
            isDefault["partialFilterExpression"].AsBsonDocument.ToJson().Should().Be(new BsonDocument("IsDefault", true).ToJson());
        }

        [Fact]
        public async Task EnsureIndexes_IsCachedPerTenant_OnceAllThreeExist()
        {
            (await Repo().EnsureIndexesAsync()).Should().BeTrue();
            await _raw.Indexes.DropOneAsync(LanguageIndexInitializer.CodeIndexName);

            (await Repo().EnsureIndexesAsync()).Should().BeTrue();

            (await IndexesAsync()).Should().NotContainKey(LanguageIndexInitializer.CodeIndexName, "the tenant was cached, so no index work ran");
        }

        // ---- C11: skip on violating data, keep the others, retry later ----

        [Fact]
        public async Task EnsureIndexes_TwoLegacyDefaults_SkipsOnlyTheDefaultIndex_AndRetriesAfterRepair()
        {
            await _languages.InsertManyAsync(new[] { Row("a", "English", "en-US", true), Row("b", "German", "de-DE", true) });

            (await Repo().EnsureIndexesAsync()).Should().BeFalse();
            var indexes = await IndexesAsync();
            indexes.Should().ContainKey(LanguageIndexInitializer.CodeIndexName).And.ContainKey(LanguageIndexInitializer.NameIndexName);
            indexes.Should().NotContainKey(LanguageIndexInitializer.DefaultIndexName);

            // A Set default repairs the data (C12) and the next language write builds the index.
            (await Service().SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" })).IsSuccess.Should().BeTrue();
            (await DefaultCountAsync()).Should().Be(1);
            (await Repo().EnsureIndexesAsync()).Should().BeTrue();
            (await IndexesAsync()).Should().ContainKey(LanguageIndexInitializer.DefaultIndexName);
        }

        [Fact]
        public async Task EnsureIndexes_CaseInsensitiveDuplicateCodes_SkipsTheCodeIndex_AndWritesStillUseServiceChecks()
        {
            await _languages.InsertManyAsync(new[] { Row("a", "English", "en-US", true), Row("b", "English (legacy)", "EN-us") });

            (await Repo().EnsureIndexesAsync()).Should().BeFalse();
            var indexes = await IndexesAsync();
            indexes.Should().NotContainKey(LanguageIndexInitializer.CodeIndexName);
            indexes.Should().ContainKey(LanguageIndexInitializer.NameIndexName).And.ContainKey(LanguageIndexInitializer.DefaultIndexName);

            var result = await Service().SaveLanguageAsync(new Language { LanguageName = "American", LanguageCode = "en-US" });
            result.Success.Should().BeFalse();
            result.ValidationErrors![0].ErrorMessage.Should().Be("Language code already exists.");
        }

        // ---- H1, C2: save semantics with the real collection ----

        [Fact]
        public async Task Save_RenameByItemId_KeepsTheRowItsIdAndCreateDate()
        {
            await _languages.InsertManyAsync(new[] { Row("a", "English", "en-US", true), Row("b", "German", "de-DE") });

            var result = await Service().SaveLanguageAsync(new Language { ItemId = "b", LanguageName = "Deutsch", LanguageCode = "de-DE" });

            result.Success.Should().BeTrue();
            var rows = await _languages.Find(FilterDefinition<BlocksLanguage>.Empty).ToListAsync();
            rows.Should().HaveCount(2);
            var b = rows.Single(r => r.ItemId == "b");
            b.LanguageName.Should().Be("Deutsch");
            b.CreateDate.Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            rows.Single(r => r.ItemId == "a").IsDefault.Should().BeTrue();
        }

        [Fact]
        public async Task Save_NameDifferingOnlyInCase_IsRefused()
        {
            await _languages.InsertOneAsync(Row("a", "English", "en-US", true));

            var result = await Service().SaveLanguageAsync(new Language { LanguageName = "english", LanguageCode = "en-GB" });

            result.ValidationErrors![0].ErrorMessage.Should().Be("Language name already exists.");
            (await _languages.CountDocumentsAsync(FilterDefinition<BlocksLanguage>.Empty)).Should().Be(1);
        }

        // ---- C7: 20 concurrent make-default calls ----

        [Fact]
        public async Task SetDefault_TwentyConcurrentCalls_EndWithExactlyOneDefault()
        {
            await _languages.InsertManyAsync(new[]
            {
                Row("a", "English", "en-US", true), Row("b", "German", "de-DE"), Row("c", "French", "fr-FR"), Row("d", "Italian", "it-IT"),
            });
            (await Repo().EnsureIndexesAsync()).Should().BeTrue();
            var names = new[] { "English", "German", "French", "Italian" };

            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() =>
                Service().SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = names[i % names.Length] }))));

            (await DefaultCountAsync()).Should().Be(1);
            results.Should().OnlyContain(r => r.IsSuccess
                || r.Errors!["languageName"] == LanguageManagementService.DefaultConflictMessage);
        }

        // ---- C8: concurrent inserts of one code ----

        [Fact]
        public async Task Save_TenConcurrentAddsOfOneCode_StoreOneRow()
        {
            await _languages.InsertOneAsync(Row("a", "English", "en-US", true));
            (await Repo().EnsureIndexesAsync()).Should().BeTrue();

            var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Task.Run(() =>
                Service().SaveLanguageAsync(new Language { LanguageName = $"Cave {i}", LanguageCode = "en-x-eec" }))));

            (await _languages.CountDocumentsAsync(l => l.LanguageCode == "en-x-eec")).Should().Be(1);
            results.Count(r => r.Success).Should().Be(1);
            results.Where(r => !r.Success).Should().OnlyContain(r => r.ErrorMessage == "Language code already exists.");
        }

        // ---- C12, C13: the _id-based clear repairs legacy data ----

        [Fact]
        public async Task SetDefault_LegacyTwoDefaults_LeavesExactlyOne()
        {
            await _languages.InsertManyAsync(new[]
            {
                Row("a", "English", "en-US", true), Row("b", "German", "de-DE", true), Row("c", "French", "fr-FR"),
            });

            (await Service().SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "French" })).IsSuccess.Should().BeTrue();

            var defaults = await _languages.Find(l => l.IsDefault).ToListAsync();
            defaults.Should().ContainSingle().Which.ItemId.Should().Be("c");
        }

        [Fact]
        public async Task SetDefault_LegacyRowsSharingACode_LeavesOnlyTheNamedOneDefault()
        {
            await _languages.InsertManyAsync(new[] { Row("l1", "German", "de-DE"), Row("l2", "German (old)", "de-DE", true) });

            (await Service().SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" })).IsSuccess.Should().BeTrue();

            var defaults = await _languages.Find(l => l.IsDefault).ToListAsync();
            defaults.Should().ContainSingle().Which.ItemId.Should().Be("l1");
        }

        // ---- C5 and A4 with the real collection ----

        [Fact]
        public async Task Delete_TheDefault_IsRefused_AndTheRowStays()
        {
            await _languages.InsertManyAsync(new[] { Row("a", "English", "en-US", true), Row("b", "German", "de-DE") });

            (await Service().DeleteAsync(new DeleteLanguageRequest { LanguageName = "English" })).IsSuccess.Should().BeFalse();
            (await Service().DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" })).IsSuccess.Should().BeTrue();

            (await _languages.Find(FilterDefinition<BlocksLanguage>.Empty).ToListAsync()).Should().ContainSingle().Which.ItemId.Should().Be("a");
        }

        [Fact]
        public async Task Save_FirstLanguageOfAnEmptyTenant_IsStoredAsTheDefault()
        {
            (await Service().SaveLanguageAsync(new Language { LanguageName = "French", LanguageCode = "fr-FR" })).Success.Should().BeTrue();

            (await _languages.Find(FilterDefinition<BlocksLanguage>.Empty).ToListAsync()).Should().ContainSingle().Which.IsDefault.Should().BeTrue();
        }
    }
}
