using Blocks.Genesis;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;

namespace Localization.DomainService.Repositories
{
    public class GlossaryHistoryRepository : IGlossaryHistoryRepository
    {
        public const string CollectionName = "GlossaryHistory";
        public const string StatusApproved = "approved";
        private static readonly DateTime _earliest = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);

        private readonly IDbContextProvider _dbContextProvider;
        private readonly RootUserLookup _users;
        private readonly ILogger<GlossaryHistoryRepository> _logger;

        /// <summary>
        /// One index per read shape of <c>GET Glossary/History</c>: one term, the whole project, status changes
        /// only, and the last approval of a term. Each sorts like the query (CreateDate, then _id, descending).
        /// </summary>
        public static IReadOnlyList<CreateIndexModel<GlossaryHistoryEntry>> Indexes { get; } = new[]
        {
            Model("ix_glossaryid_createdate", Builders<GlossaryHistoryEntry>.IndexKeys
                .Ascending(e => e.GlossaryId).Descending(e => e.CreateDate).Descending(e => e.ItemId)),
            Model("ix_createdate", Builders<GlossaryHistoryEntry>.IndexKeys
                .Descending(e => e.CreateDate).Descending(e => e.ItemId)),
            Model("ix_changedfields_createdate", Builders<GlossaryHistoryEntry>.IndexKeys
                .Ascending(e => e.ChangedFields).Descending(e => e.CreateDate)),
            Model("ix_glossaryid_statusafter", Builders<GlossaryHistoryEntry>.IndexKeys
                .Ascending(e => e.GlossaryId).Ascending(e => e.StatusAfter).Descending(e => e.CreateDate))
        };

        public GlossaryHistoryRepository(IDbContextProvider dbContextProvider, IConfiguration configuration,
                                         ILogger<GlossaryHistoryRepository>? logger = null)
        {
            _dbContextProvider = dbContextProvider;
            _users = new RootUserLookup(dbContextProvider, configuration);
            _logger = logger ?? NullLogger<GlossaryHistoryRepository>.Instance;
        }

        /// <summary>The caller's tenant collection; the first use per database starts the index creation in the background.</summary>
        private IMongoCollection<GlossaryHistoryEntry> Collection()
        {
            var tenantId = BlocksContext.GetContext()?.TenantId
                ?? throw new InvalidOperationException("A tenant context is required for the glossary history.");
            var database = _dbContextProvider.GetDatabase(tenantId);
            _ = MongoIndexEnsurer.EnsureAsync(database, CollectionName, Indexes, _logger);
            return database.GetCollection<GlossaryHistoryEntry>(CollectionName);
        }

        public Task InsertAsync(GlossaryHistoryEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            return Collection().InsertOneAsync(entry);
        }

        public Task InsertManyAsync(IReadOnlyCollection<GlossaryHistoryEntry> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);
            if (entries.Count == 0) return Task.CompletedTask;
            return Collection().InsertManyAsync(entries, new InsertManyOptions { IsOrdered = false });
        }

        public async Task<GlossaryHistoryEntry?> GetByIdAsync(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            return await Collection().Find(Builders<GlossaryHistoryEntry>.Filter.Eq(e => e.ItemId, itemId)).FirstOrDefaultAsync().ConfigureAwait(false);
        }

        public async Task<(List<GlossaryHistoryEntry> Items, long TotalCount)> QueryAsync(GlossaryHistoryQuery query)
        {
            ArgumentNullException.ThrowIfNull(query);
            var collection = Collection();
            var filter = BuildFilter(query);

            var findTask = collection.Find(filter)
                .Sort(Builders<GlossaryHistoryEntry>.Sort.Descending(e => e.CreateDate).Descending(e => e.ItemId))
                .Skip(query.PageNumber * query.PageSize)
                .Limit(query.PageSize)
                .ToListAsync();
            var countTask = collection.CountDocumentsAsync(filter);
            await Task.WhenAll(findTask, countTask).ConfigureAwait(false);

            return (await findTask.ConfigureAwait(false), await countTask.ConfigureAwait(false));
        }

        internal static FilterDefinition<GlossaryHistoryEntry> BuildFilter(GlossaryHistoryQuery query)
        {
            var builder = Builders<GlossaryHistoryEntry>.Filter;
            var filters = new List<FilterDefinition<GlossaryHistoryEntry>>();

            if (!string.IsNullOrEmpty(query.GlossaryId))
                filters.Add(builder.Eq(e => e.GlossaryId, query.GlossaryId));
            if (query.Actions is { Count: > 0 })
                filters.Add(builder.In(e => e.Action, query.Actions));
            if (!string.IsNullOrEmpty(query.UserId))
                filters.Add(builder.Eq(e => e.UserId, query.UserId));
            // A Created entry always lists "status" (its status goes from nothing to a value), so this filter also
            // returns the Created entries.
            if (query.StatusChangesOnly)
                filters.Add(builder.AnyEq(e => e.ChangedFields, Services.GlossaryHistoryDiff.Status));
            // Always bounded below, so the count of a filter on Action or UserId alone can scan ix_createdate
            // instead of the collection (every entry has a CreateDate).
            filters.Add(builder.Gte(e => e.CreateDate, query.From ?? _earliest));
            if (query.To.HasValue)
                filters.Add(builder.Lte(e => e.CreateDate, query.To.Value));

            return builder.And(filters);
        }

        public async Task<GlossaryHistoryEntry?> GetLastApprovalAsync(string glossaryId)
        {
            var builder = Builders<GlossaryHistoryEntry>.Filter;
            var filter = builder.And(
                builder.Eq(e => e.GlossaryId, glossaryId),
                builder.Eq(e => e.StatusAfter, StatusApproved),
                builder.Ne(e => e.StatusBefore, StatusApproved));

            return await Collection().Find(filter)
                .Sort(Builders<GlossaryHistoryEntry>.Sort.Descending(e => e.CreateDate))
                .Limit(1)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }

        public Task<Dictionary<string, User>> GetUsersAsync(IEnumerable<string?> userIds) => _users.GetUsersAsync(userIds);

        private static CreateIndexModel<GlossaryHistoryEntry> Model(string name, IndexKeysDefinition<GlossaryHistoryEntry> keys) =>
            new(keys, new CreateIndexOptions { Name = name });
    }
}
