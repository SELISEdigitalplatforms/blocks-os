using Blocks.Genesis;
using FluentValidation;
using MongoDB.Driver;

namespace Identifier.DomainService.Preference.Services
{
    /// <summary>
    /// Keeps each user's settings in the root database's <c>BlocksUserPreferences</c> collection
    /// (<see cref="BlocksUserPreference"/>), one document per user and setting.
    /// </summary>
    /// <remarks>
    /// Always the root database, never the impersonated project's: a user's settings are the
    /// user's, and would otherwise differ from one project to the next.
    /// Settings saved before this collection existed sit in Genesis's key-value store under
    /// <c>user-preference::{userId}::{key}</c>. They are still read when the collection has no
    /// document for the key, so nobody loses a layout; the next save writes the collection.
    /// </remarks>
    public sealed class BlocksUserPreferenceService : IBlocksUserPreferenceService
    {
        private const string _legacyStoreKeyPrefix = "user-preference";
        private const string _userKeyIndexName = "UserId_Key_unique";

        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksSecret _blocksSecret;
        private readonly IKeyValueStore _legacyStore;
        private readonly IValidator<SaveBlocksUserPreferenceRequest> _saveValidator;

        // Created on first use; reset after a failure so the next call tries again.
        private Task? _ensureIndexes;
        private readonly object _indexLock = new();

        public BlocksUserPreferenceService(
            IDbContextProvider dbContextProvider,
            IBlocksSecret blocksSecret,
            IKeyValueStore legacyStore,
            IValidator<SaveBlocksUserPreferenceRequest> saveValidator)
        {
            _dbContextProvider = dbContextProvider;
            _blocksSecret = blocksSecret;
            _legacyStore = legacyStore;
            _saveValidator = saveValidator;
        }

        /// <summary>Where a setting saved before <c>BlocksUserPreferences</c> sits in the key-value store.</summary>
        public static string LegacyStoreKey(string userId, string key) => $"{_legacyStoreKeyPrefix}::{userId}::{key}";

        public async Task<GetBlocksUserPreferenceResponse> GetAsync(GetBlocksUserPreferenceRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var userId = CurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return new GetBlocksUserPreferenceResponse { IsSuccess = false, Key = request.Key, Errors = NoUser() };
            if (!BlocksUserPreferenceKeys.IsKnown(request.Key))
                return new GetBlocksUserPreferenceResponse { IsSuccess = false, Key = request.Key, Errors = UnknownKey() };

            var saved = await Preferences()
                .Find(ForUserAndKey(userId, request.Key))
                .Project(p => p.Value)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            var value = saved ?? await _legacyStore
                .GetAsync<string>(LegacyStoreKey(userId, request.Key), impersonated: false, cancellationToken)
                .ConfigureAwait(false);

            return new GetBlocksUserPreferenceResponse { IsSuccess = true, Key = request.Key, Value = value };
        }

        public async Task<BaseResponse> SaveAsync(SaveBlocksUserPreferenceRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var validation = await _saveValidator.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
            if (!validation.IsValid)
            {
                return new BaseResponse
                {
                    IsSuccess = false,
                    Errors = validation.Errors
                        .GroupBy(e => e.PropertyName)
                        .ToDictionary(g => g.Key, g => g.First().ErrorMessage),
                };
            }

            var userId = CurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return new BaseResponse { IsSuccess = false, Errors = NoUser() };

            await EnsureIndexesAsync().ConfigureAwait(false);

            try
            {
                await UpsertAsync(userId, request, cancellationToken).ConfigureAwait(false);
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                // Two saves for a new (user, key) raced to insert; the loser updates the winner's document.
                await UpsertAsync(userId, request, cancellationToken).ConfigureAwait(false);
            }

            return new BaseResponse { IsSuccess = true, Errors = new Dictionary<string, string>() };
        }

        private Task<UpdateResult> UpsertAsync(string userId, SaveBlocksUserPreferenceRequest request, CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;
            var update = Builders<BlocksUserPreference>.Update
                .Set(p => p.Value, request.Value)
                .Set(p => p.LastUpdatedDate, now)
                .SetOnInsert(p => p.ItemId, Guid.NewGuid().ToString())
                .SetOnInsert(p => p.UserId, userId)
                .SetOnInsert(p => p.Key, request.Key)
                .SetOnInsert(p => p.CreateDate, now);

            return Preferences().UpdateOneAsync(
                ForUserAndKey(userId, request.Key),
                update,
                new UpdateOptions { IsUpsert = true },
                cancellationToken);
        }

        private Task EnsureIndexesAsync()
        {
            lock (_indexLock)
            {
                if (_ensureIndexes is null || _ensureIndexes.IsFaulted || _ensureIndexes.IsCanceled)
                {
                    _ensureIndexes = Preferences().Indexes.CreateOneAsync(new CreateIndexModel<BlocksUserPreference>(
                        Builders<BlocksUserPreference>.IndexKeys.Ascending(p => p.UserId).Ascending(p => p.Key),
                        new CreateIndexOptions { Name = _userKeyIndexName, Unique = true }));
                }
                return _ensureIndexes;
            }
        }

        // Resolved per call: this service is a singleton, and only ever reads the root database.
        private IMongoCollection<BlocksUserPreference> Preferences() =>
            _dbContextProvider
                .GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName)
                .GetCollection<BlocksUserPreference>(BlocksUserPreference.CollectionName);

        private static FilterDefinition<BlocksUserPreference> ForUserAndKey(string userId, string key) =>
            Builders<BlocksUserPreference>.Filter.Eq(p => p.UserId, userId)
            & Builders<BlocksUserPreference>.Filter.Eq(p => p.Key, key);

        private static string CurrentUserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;

        private static Dictionary<string, string> NoUser() =>
            new() { { "user", "Preferences belong to a signed-in user." } };

        private static Dictionary<string, string> UnknownKey() =>
            new() { { "Key", "Key is not a known preference." } };
    }
}
