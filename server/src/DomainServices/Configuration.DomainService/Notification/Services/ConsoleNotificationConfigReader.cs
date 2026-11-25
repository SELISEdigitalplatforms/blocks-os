using System.Text.RegularExpressions;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Configuration.DomainService.Notification.Services
{
    /// <summary>
    /// Reads the console's own notification configs for os <c>Notification/Gets</c> with <c>includeConsoleBuiltIns</c>:
    /// the <c>notification-config:*</c> rows of the root tenant's database and of <c>BlocksRootDb</c>. Never writes.
    /// </summary>
    public interface IConsoleNotificationConfigReader
    {
        /// <summary>
        /// Every stored config of the root tenant's database, then those of <c>BlocksRootDb</c> whose trimmed name the
        /// root tenant's database does not have (the dispatcher's "own row, else root" precedence). Unfiltered: the
        /// caller decides which rows to list. Throws when a read fails.
        /// </summary>
        Task<IReadOnlyList<NotificationConfiguration>> GetAsync(Tenant rootTenant);
    }

    /// <inheritdoc />
    public sealed class ConsoleNotificationConfigReader : IConsoleNotificationConfigReader
    {
        private const string KeyValueCollectionName = "KeyValueStores";
        private const string KeyPrefix = "notification-config:";

        // Anchored, so the Key index serves it (as Genesis's MongoKeyValueStore prefix reads).
        private static readonly FilterDefinition<KeyValueEntry> PrefixFilter =
            Builders<KeyValueEntry>.Filter.Regex(e => e.Key, new BsonRegularExpression("^" + Regex.Escape(KeyPrefix)));

        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksSecret _blocksSecret;

        public ConsoleNotificationConfigReader(IDbContextProvider dbContextProvider, IBlocksSecret blocksSecret)
        {
            _dbContextProvider = dbContextProvider;
            _blocksSecret = blocksSecret;
        }

        public async Task<IReadOnlyList<NotificationConfiguration>> GetAsync(Tenant rootTenant)
        {
            ArgumentNullException.ThrowIfNull(rootTenant);

            var rows = await ReadAsync(RootTenantDatabase(rootTenant));
            if (IsBlocksRootDb(rootTenant))
            {
                return rows;
            }

            var names = rows.Select(NameOf).ToHashSet(StringComparer.Ordinal);
            var rootDbRows = await ReadAsync(_dbContextProvider.GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName));
            rows.AddRange(rootDbRows.Where(r => !names.Contains(NameOf(r))));
            return rows;
        }

        private IMongoDatabase RootTenantDatabase(Tenant rootTenant) =>
            !string.IsNullOrWhiteSpace(rootTenant.DbConnectionString) && !string.IsNullOrWhiteSpace(rootTenant.DBName)
                ? _dbContextProvider.GetDatabase(rootTenant.DbConnectionString, rootTenant.DBName)
                : _dbContextProvider.GetDatabase(rootTenant.TenantId);

        /// <summary>
        /// The root tenant's database is <c>BlocksRootDb</c> itself: same database name on the same connection. A tenant
        /// without database settings (opened by id) is never matched; reading both is still correct, the name shadowing
        /// removes the duplicates.
        /// </summary>
        private bool IsBlocksRootDb(Tenant rootTenant) =>
            string.Equals(rootTenant.DBName, _blocksSecret.RootDatabaseName, StringComparison.Ordinal)
            && string.Equals(rootTenant.DbConnectionString, _blocksSecret.DatabaseConnectionString, StringComparison.Ordinal);

        internal static string NameOf(NotificationConfiguration configuration) => configuration.Name?.Trim() ?? string.Empty;

        /// <summary>One prefix read of the key-value rows. As the propagator reads them: an entry whose value is not a document is skipped.</summary>
        private static async Task<List<NotificationConfiguration>> ReadAsync(IMongoDatabase database)
        {
            var entries = await database.GetCollection<KeyValueEntry>(KeyValueCollectionName)
                .Find(PrefixFilter)
                .ToListAsync();

            return entries
                .Where(e => e.Value is not null && e.Value.IsBsonDocument)
                .Select(e => BsonSerializer.Deserialize<NotificationConfiguration>(e.Value.AsBsonDocument))
                .ToList();
        }
    }
}
