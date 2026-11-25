using Blocks.Genesis;
using Localization.DomainService.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Localization.DomainService.Repositories
{
    public class LanguageRepository : ILanguageRepository
    {
        private readonly IDbContextProvider _dbContextProvider;
        private readonly ILogger<LanguageRepository> _logger;
        private const string _collectionName = "BlocksLanguages";

        private static FilterDefinitionBuilder<BlocksLanguage> Filter => Builders<BlocksLanguage>.Filter;

        public LanguageRepository(IDbContextProvider dbContextProvider, ILogger<LanguageRepository>? logger = null)
        {
            _dbContextProvider = dbContextProvider;
            _logger = logger ?? NullLogger<LanguageRepository>.Instance;
        }

        private static string TenantId => BlocksContext.GetContext()?.TenantId ?? "";

        private IMongoDatabase Database => _dbContextProvider.GetDatabase(TenantId);

        private IMongoCollection<BlocksLanguage> Collection => Database.GetCollection<BlocksLanguage>(_collectionName);

        public async Task<bool> EnsureIndexesAsync()
        {
            try
            {
                var collection = Database.GetCollection<BsonDocument>(_collectionName);
                return await LanguageIndexInitializer.EnsureAsync(TenantId, collection, _logger);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Language indexes not ensured for tenant {TenantId}", TenantId);
                return false;
            }
        }

        public async Task<List<Language>> GetAllLanguagesAsync()
        {
            var collection = Database.GetCollection<Language>(_collectionName);

            return await collection.Find(_ => true).ToListAsync();
        }

        public async Task<List<Language>> GetAllLanguagesAsync(string projectKey)
        {
            var dataBase = _dbContextProvider.GetDatabase(projectKey);
            var collection = dataBase.GetCollection<Language>(_collectionName);

            return await collection.Find(_ => true).ToListAsync();
        }

        public async Task<BlocksLanguage?> GetLanguageByIdAsync(string itemId)
        {
            return await Collection.Find(Filter.Eq(x => x.ItemId, itemId)).FirstOrDefaultAsync();
        }

        public async Task<BlocksLanguage> GetLanguageByNameAsync(string languageName)
        {
            return await Collection.Find(Filter.Eq(x => x.LanguageName, languageName)).FirstOrDefaultAsync();
        }

        public async Task<BlocksLanguage?> GetDefaultLanguageAsync()
        {
            return await Collection.Find(Filter.Eq(x => x.IsDefault, true)).FirstOrDefaultAsync();
        }

        public async Task<bool> AnyLanguageAsync()
        {
            return await Collection.CountDocumentsAsync(Filter.Empty, new CountOptions { Limit = 1 }) > 0;
        }

        public Task<bool> CodeExistsAsync(string languageCode, string? excludeItemId) =>
            ExistsCaseInsensitiveAsync(Filter.Eq(x => x.LanguageCode, languageCode), excludeItemId);

        public Task<bool> NameExistsAsync(string languageName, string? excludeItemId) =>
            ExistsCaseInsensitiveAsync(Filter.Eq(x => x.LanguageName, languageName), excludeItemId);

        private async Task<bool> ExistsCaseInsensitiveAsync(FilterDefinition<BlocksLanguage> match, string? excludeItemId)
        {
            var filter = string.IsNullOrEmpty(excludeItemId)
                ? match
                : Filter.And(match, Filter.Ne(x => x.ItemId, excludeItemId));

            // The same collation as the unique indexes, so this check and the index agree.
            var options = new CountOptions { Limit = 1, Collation = LanguageIndexInitializer.CaseInsensitive };
            return await Collection.CountDocumentsAsync(filter, options) > 0;
        }

        public async Task InsertAsync(BlocksLanguage language)
        {
            await Collection.InsertOneAsync(language);
        }

        public async Task<bool> UpdateNameAndCodeAsync(string itemId, string languageName, string languageCode)
        {
            // Never writes IsDefault or CreateDate, so a concurrent Set default cannot be undone by a stale read.
            var update = Builders<BlocksLanguage>.Update
                .Set(x => x.LanguageName, languageName)
                .Set(x => x.LanguageCode, languageCode)
                .Set(x => x.LastUpdateDate, DateTime.UtcNow);

            var result = await Collection.UpdateOneAsync(Filter.Eq(x => x.ItemId, itemId), update);
            return !result.IsAcknowledged || result.MatchedCount > 0;
        }

        public async Task ClearDefaultExceptAsync(string itemId)
        {
            var filter = Filter.And(
                Filter.Ne(x => x.ItemId, itemId),
                Filter.Eq(x => x.IsDefault, true));
            var update = Builders<BlocksLanguage>.Update
                .Set(x => x.IsDefault, false)
                .Set(x => x.LastUpdateDate, DateTime.UtcNow);

            await Collection.UpdateManyAsync(filter, update);
        }

        public async Task<bool> SetDefaultAsync(string itemId)
        {
            var update = Builders<BlocksLanguage>.Update
                .Set(x => x.IsDefault, true)
                .Set(x => x.LastUpdateDate, DateTime.UtcNow);

            var result = await Collection.UpdateOneAsync(Filter.Eq(x => x.ItemId, itemId), update);
            return !result.IsAcknowledged || result.MatchedCount > 0;
        }

        public async Task<bool> DeleteNonDefaultAsync(string itemId)
        {
            var filter = Filter.And(
                Filter.Eq(x => x.ItemId, itemId),
                Filter.Ne(x => x.IsDefault, true));

            var result = await Collection.DeleteOneAsync(filter);
            return !result.IsAcknowledged || result.DeletedCount > 0;
        }
    }
}
