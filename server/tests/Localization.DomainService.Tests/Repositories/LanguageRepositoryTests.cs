using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using FluentAssertions;
using Moq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Xunit;
using Localization.DomainService.Tests.Shared;

namespace Localization.DomainService.Tests.Repositories
{
    public class LanguageRepositoryTests
    {
        private readonly Mock<IDbContextProvider> _dbContextProvider;
        private readonly Mock<IMongoDatabase> _database;
        private readonly Mock<IMongoCollection<BlocksLanguage>> _collection;
        private readonly Mock<IMongoCollection<Language>> _languageCollection;
        private readonly LanguageRepository _repo;

        public LanguageRepositoryTests()
        {
            _dbContextProvider = new Mock<IDbContextProvider>();
            _database = new Mock<IMongoDatabase>();
            _collection = new Mock<IMongoCollection<BlocksLanguage>>();
            _languageCollection = new Mock<IMongoCollection<Language>>();

            _dbContextProvider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database.Object);
            _database.Setup(x => x.GetCollection<BlocksLanguage>(It.IsAny<string>(), null)).Returns(_collection.Object);
            _database.Setup(x => x.GetCollection<Language>(It.IsAny<string>(), null)).Returns(_languageCollection.Object);

            _repo = new LanguageRepository(_dbContextProvider.Object);
        }

        private static BsonDocument Render(FilterDefinition<BlocksLanguage> filter) =>
            filter.Render(new RenderArgs<BlocksLanguage>(BsonSerializer.LookupSerializer<BlocksLanguage>(), BsonSerializer.SerializerRegistry));

        private static BsonDocument Render(UpdateDefinition<BlocksLanguage> update) =>
            update.Render(new RenderArgs<BlocksLanguage>(BsonSerializer.LookupSerializer<BlocksLanguage>(), BsonSerializer.SerializerRegistry)).AsBsonDocument;

        #region Writes

        [Fact]
        public async Task InsertAsync_InsertsTheLanguage()
        {
            var language = new BlocksLanguage { ItemId = "l1", LanguageName = "English", LanguageCode = "en-US" };

            await _repo.InsertAsync(language);

            _collection.Verify(x => x.InsertOneAsync(language, It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task UpdateNameAndCodeAsync_FiltersById_AndNeverWritesIsDefaultOrCreateDate()
        {
            FilterDefinition<BlocksLanguage>? filter = null;
            UpdateDefinition<BlocksLanguage>? update = null;
            _collection.Setup(x => x.UpdateOneAsync(It.IsAny<FilterDefinition<BlocksLanguage>>(), It.IsAny<UpdateDefinition<BlocksLanguage>>(),
                    It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
                .Callback<FilterDefinition<BlocksLanguage>, UpdateDefinition<BlocksLanguage>, UpdateOptions, CancellationToken>((f, u, o, _) =>
                {
                    filter = f;
                    update = u;
                    (o?.IsUpsert ?? false).Should().BeFalse();
                })
                .ReturnsAsync(new UpdateResult.Acknowledged(1, 1, null));

            var matched = await _repo.UpdateNameAndCodeAsync("l1", "Deutsch", "de-DE");

            matched.Should().BeTrue();
            Render(filter!).ToJson().Should().Be(new BsonDocument("_id", "l1").ToJson());
            var set = Render(update!)["$set"].AsBsonDocument;
            set.Names.Should().BeEquivalentTo("LanguageName", "LanguageCode", "LastUpdateDate");
            set["LanguageName"].AsString.Should().Be("Deutsch");
            set["LanguageCode"].AsString.Should().Be("de-DE");
        }

        [Fact]
        public async Task UpdateNameAndCodeAsync_ReturnsFalse_WhenNothingMatched()
        {
            _collection.Setup(x => x.UpdateOneAsync(It.IsAny<FilterDefinition<BlocksLanguage>>(), It.IsAny<UpdateDefinition<BlocksLanguage>>(),
                    It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UpdateResult.Acknowledged(0, 0, null));

            (await _repo.UpdateNameAndCodeAsync("gone", "Deutsch", "de-DE")).Should().BeFalse();
        }

        [Fact]
        public async Task ClearDefaultExceptAsync_FiltersByIdNotByNameOrCode()
        {
            FilterDefinition<BlocksLanguage>? filter = null;
            UpdateDefinition<BlocksLanguage>? update = null;
            _collection.Setup(x => x.UpdateManyAsync(It.IsAny<FilterDefinition<BlocksLanguage>>(), It.IsAny<UpdateDefinition<BlocksLanguage>>(),
                    It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
                .Callback<FilterDefinition<BlocksLanguage>, UpdateDefinition<BlocksLanguage>, UpdateOptions, CancellationToken>((f, u, _, _) =>
                {
                    filter = f;
                    update = u;
                })
                .ReturnsAsync(Mock.Of<UpdateResult>());

            await _repo.ClearDefaultExceptAsync("l1");

            Render(filter!).ToJson().Should().Be(BsonDocument.Parse("{ _id: { $ne: 'l1' }, IsDefault: true }").ToJson());
            Render(update!)["$set"]["IsDefault"].AsBoolean.Should().BeFalse();
        }

        [Fact]
        public async Task SetDefaultAsync_SetsIsDefaultById()
        {
            FilterDefinition<BlocksLanguage>? filter = null;
            UpdateDefinition<BlocksLanguage>? update = null;
            _collection.Setup(x => x.UpdateOneAsync(It.IsAny<FilterDefinition<BlocksLanguage>>(), It.IsAny<UpdateDefinition<BlocksLanguage>>(),
                    It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
                .Callback<FilterDefinition<BlocksLanguage>, UpdateDefinition<BlocksLanguage>, UpdateOptions, CancellationToken>((f, u, _, _) =>
                {
                    filter = f;
                    update = u;
                })
                .ReturnsAsync(new UpdateResult.Acknowledged(1, 1, null));

            (await _repo.SetDefaultAsync("l1")).Should().BeTrue();

            Render(filter!).ToJson().Should().Be(new BsonDocument("_id", "l1").ToJson());
            Render(update!)["$set"]["IsDefault"].AsBoolean.Should().BeTrue();
        }

        [Fact]
        public async Task DeleteNonDefaultAsync_OnlyDeletesANonDefaultRowById()
        {
            FilterDefinition<BlocksLanguage>? filter = null;
            _collection.Setup(x => x.DeleteOneAsync(It.IsAny<FilterDefinition<BlocksLanguage>>(), It.IsAny<CancellationToken>()))
                .Callback<FilterDefinition<BlocksLanguage>, CancellationToken>((f, _) => filter = f)
                .ReturnsAsync(new DeleteResult.Acknowledged(0));

            var deleted = await _repo.DeleteNonDefaultAsync("l1");

            deleted.Should().BeFalse();
            Render(filter!).ToJson().Should().Be(BsonDocument.Parse("{ _id: 'l1', IsDefault: { $ne: true } }").ToJson());
        }

        #endregion

        #region Reads

        [Fact]
        public async Task CodeExistsAsync_UsesTheIndexCollation_AndExcludesTheTarget()
        {
            FilterDefinition<BlocksLanguage>? filter = null;
            CountOptions? options = null;
            _collection.Setup(x => x.CountDocumentsAsync(It.IsAny<FilterDefinition<BlocksLanguage>>(), It.IsAny<CountOptions>(), It.IsAny<CancellationToken>()))
                .Callback<FilterDefinition<BlocksLanguage>, CountOptions, CancellationToken>((f, o, _) =>
                {
                    filter = f;
                    options = o;
                })
                .ReturnsAsync(1);

            (await _repo.CodeExistsAsync("en-US", "l1")).Should().BeTrue();

            Render(filter!).ToJson().Should().Be(BsonDocument.Parse("{ LanguageCode: 'en-US', _id: { $ne: 'l1' } }").ToJson());
            options!.Collation.Should().Be(LanguageIndexInitializer.CaseInsensitive);
        }

        [Fact]
        public async Task NameExistsAsync_WithoutTarget_MatchesOnlyTheName()
        {
            FilterDefinition<BlocksLanguage>? filter = null;
            _collection.Setup(x => x.CountDocumentsAsync(It.IsAny<FilterDefinition<BlocksLanguage>>(), It.IsAny<CountOptions>(), It.IsAny<CancellationToken>()))
                .Callback<FilterDefinition<BlocksLanguage>, CountOptions, CancellationToken>((f, _, _) => filter = f)
                .ReturnsAsync(0);

            (await _repo.NameExistsAsync("English", null)).Should().BeFalse();

            Render(filter!).ToJson().Should().Be(new BsonDocument("LanguageName", "English").ToJson());
        }

        [Fact]
        public async Task GetAllLanguagesAsync_ReturnsAllLanguages()
        {
            var languages = new List<Language>
            {
                new Language { ItemId = "l1", LanguageName = "English", LanguageCode = "en", IsDefault = true },
                new Language { ItemId = "l2", LanguageName = "German", LanguageCode = "de", IsDefault = false }
            };
            MockCursorHelper.SetupFindAsync(_languageCollection, languages);

            var result = await _repo.GetAllLanguagesAsync();

            result.Should().HaveCount(2);
            result[0].LanguageName.Should().Be("English");
            result[1].LanguageName.Should().Be("German");
        }

        [Fact]
        public async Task GetAllLanguagesAsync_ReturnsEmpty_WhenNoLanguages()
        {
            MockCursorHelper.SetupFindAsyncEmpty(_languageCollection);

            var result = await _repo.GetAllLanguagesAsync();

            result.Should().BeEmpty();
        }

        [Fact]
        public async Task GetLanguageByNameAsync_ReturnsLanguage_WhenFound()
        {
            var lang = new BlocksLanguage { ItemId = "l1", LanguageName = "English", LanguageCode = "en" };
            MockCursorHelper.SetupFindAsync(_collection, new List<BlocksLanguage> { lang });

            var result = await _repo.GetLanguageByNameAsync("English");

            result.Should().NotBeNull();
            result.LanguageName.Should().Be("English");
        }

        [Fact]
        public async Task GetLanguageByNameAsync_ReturnsNull_WhenNotFound()
        {
            MockCursorHelper.SetupFindAsyncEmpty(_collection);

            var result = await _repo.GetLanguageByNameAsync("NonExistent");

            result.Should().BeNull();
        }

        [Fact]
        public async Task GetLanguageByIdAsync_ReturnsLanguage_WhenFound()
        {
            var lang = new BlocksLanguage { ItemId = "l1", LanguageName = "English", LanguageCode = "en" };
            MockCursorHelper.SetupFindAsync(_collection, new List<BlocksLanguage> { lang });

            var result = await _repo.GetLanguageByIdAsync("l1");

            result!.ItemId.Should().Be("l1");
        }

        [Fact]
        public async Task EnsureIndexesAsync_NeverThrows()
        {
            _database.Setup(x => x.GetCollection<BsonDocument>(It.IsAny<string>(), null)).Throws(new InvalidOperationException("boom"));

            (await _repo.EnsureIndexesAsync()).Should().BeFalse();
        }

        #endregion
    }
}
