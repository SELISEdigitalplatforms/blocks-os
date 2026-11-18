using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.ResponseModel;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Configuration.DomainService.Notification.Services
{
    /// <summary>
    /// The notification configuration reads of the logic area (<c>Notification/Gets</c> and <c>Notification/Get</c>),
    /// which logic's own CloudConfiguration service answered before Phase 5. Under impersonation they read the root
    /// database (<c>BlocksRootDb</c>, key-value rows with <c>impersonated: false</c>); otherwise the caller's tenant.
    /// <c>Gets</c> and <c>Get</c> use the same scope, or a listed row would open as null.
    /// </summary>
    public interface ILogicNotificationReader
    {
        Task<GetNotificationConfigurationsResponse> GetsAsync(GetNotificationConfigurationsRequest request);

        Task<NotificationConfiguration?> GetAsync(string itemId);
    }

    /// <inheritdoc />
    public sealed class LogicNotificationReader : ILogicNotificationReader
    {
        public const string RootDatabaseName = "BlocksRootDb";
        private const string CollectionName = "NotificationConfigurations";
        private const string KeyPrefix = "notification-config:";

        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksSecret _blocksSecret;
        private readonly IKeyValueStore _keyValueStore;

        public LogicNotificationReader(IDbContextProvider dbContextProvider, IBlocksSecret blocksSecret, IKeyValueStore keyValueStore)
        {
            _dbContextProvider = dbContextProvider;
            _blocksSecret = blocksSecret;
            _keyValueStore = keyValueStore;
        }

        private (IMongoDatabase? Database, bool KvImpersonated) ReadScope()
        {
            if (BlocksContext.GetContext()?.Impersonated == true)
            {
                return (_dbContextProvider.GetDatabase(_blocksSecret.DatabaseConnectionString, RootDatabaseName), false);
            }

            return (_dbContextProvider.GetDatabase(), true);
        }

        // Live check: does the database this read uses still have the old collection? A null database (no context) keeps the old path.
        private static async Task<bool> LegacyCollectionExistsAsync(IMongoDatabase? database)
        {
            if (database is null)
            {
                return true;
            }

            using var names = await database.ListCollectionNamesAsync(new ListCollectionNamesOptions
            {
                Filter = new BsonDocument("name", CollectionName)
            });

            return await names.AnyAsync();
        }

        private IMongoCollection<NotificationConfiguration> Collection(IMongoDatabase? database) =>
            database is not null
                ? database.GetCollection<NotificationConfiguration>(CollectionName)
                : _dbContextProvider.GetCollection<NotificationConfiguration>(CollectionName);

        public async Task<NotificationConfiguration?> GetAsync(string itemId)
        {
            var (database, kvImpersonated) = ReadScope();
            if (!await LegacyCollectionExistsAsync(database))
            {
                var all = await _keyValueStore.GetByPrefixAsync<NotificationConfiguration>(KeyPrefix, impersonated: kvImpersonated);
                return all.FirstOrDefault(c => c.ItemId == itemId);
            }

            var filter = Builders<NotificationConfiguration>.Filter.Eq(mc => mc.ItemId, itemId);
            return await (await Collection(database).FindAsync(filter)).FirstOrDefaultAsync();
        }

        public async Task<GetNotificationConfigurationsResponse> GetsAsync(GetNotificationConfigurationsRequest request)
        {
            var (database, kvImpersonated) = ReadScope();
            var collection = Collection(database);

            if (!await LegacyCollectionExistsAsync(database))
            {
                // The old collection is gone (moved to KeyValueStores): same sort, page and count, in memory.
                var all = await _keyValueStore.GetByPrefixAsync<NotificationConfiguration>(KeyPrefix, impersonated: kvImpersonated);
                return new GetNotificationConfigurationsResponse
                {
                    // PageSize <= 0 means "all rows", as Mongo Limit = 0 does.
                    Configurations = (request.PageSize > 0
                        ? all.OrderByDescending(n => n.CreatedDate).Skip(request.PageSize * request.Page).Take(request.PageSize)
                        : all.OrderByDescending(n => n.CreatedDate)).ToList(),
                    TotalCount = all.Count,
                    IsSuccess = true
                };
            }

            var options = new FindOptions<NotificationConfiguration>
            {
                Skip = request.PageSize * request.Page,
                Limit = request.PageSize,
                Sort = Builders<NotificationConfiguration>.Sort.Descending(n => n.CreatedDate)
            };

            var configurations = await (await collection.FindAsync(FilterDefinition<NotificationConfiguration>.Empty, options)).ToListAsync();
            var totalCount = await collection.CountDocumentsAsync(_ => true);

            return new GetNotificationConfigurationsResponse
            {
                Configurations = configurations,
                TotalCount = totalCount,
                IsSuccess = true
            };
        }
    }
}
