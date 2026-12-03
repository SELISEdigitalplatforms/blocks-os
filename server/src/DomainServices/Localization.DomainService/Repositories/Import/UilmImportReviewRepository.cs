using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Blocks.Genesis;
using Localization.DomainService.Services.Import;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Localization.DomainService.Repositories.Import
{
    /// <summary>The review store of the Localization key import, in the caller's tenant database (SPEC20 §6.4).</summary>
    internal interface IUilmImportReviewRepository
    {
        /// <summary>Stores the rows (in batches), then the review, so a review is never visible without its rows.</summary>
        Task SaveAsync(UilmImportReviewDocument review, IReadOnlyList<UilmImportReviewKeyDocument> rows, CancellationToken cancellationToken = default);

        /// <summary>The review, when it exists, was created by <paramref name="createdBy"/> and has not expired; otherwise null.</summary>
        Task<UilmImportReviewDocument?> GetAsync(string reviewId, string createdBy, CancellationToken cancellationToken = default);

        /// <summary>One page of the review's rows, sorted by row index, with the total of the filtered rows.</summary>
        Task<(long TotalCount, List<UilmImportReviewKeyDocument> Rows)> GetRowsAsync(
            string reviewId, string? status, string? moduleName, string? search, int page, int pageSize, CancellationToken cancellationToken = default);

        /// <summary>Sets AppliedAt only while it is still null. False when another request applied the review first.</summary>
        Task<bool> MarkAppliedAsync(string reviewId, string createdBy, DateTime appliedAt, CancellationToken cancellationToken = default);
    }

    internal sealed class UilmImportReviewRepository : IUilmImportReviewRepository
    {
        public const string ReviewsCollection = "UilmImportReviews";
        public const string RowsCollection = "UilmImportReviewKeys";

        private readonly IDbContextProvider _dbContextProvider;
        private readonly ConcurrentDictionary<string, Lazy<Task>> _indexesEnsured = new(StringComparer.Ordinal);

        public UilmImportReviewRepository(IDbContextProvider dbContextProvider)
        {
            _dbContextProvider = dbContextProvider;
        }

        private IMongoDatabase Database() => _dbContextProvider.GetDatabase(BlocksContext.GetContext()?.TenantId ?? "");

        private static IMongoCollection<UilmImportReviewDocument> Reviews(IMongoDatabase database) => database.GetCollection<UilmImportReviewDocument>(ReviewsCollection);

        private static IMongoCollection<UilmImportReviewKeyDocument> Rows(IMongoDatabase database) => database.GetCollection<UilmImportReviewKeyDocument>(RowsCollection);

        /// <summary>Creates the TTL and lookup indexes once per tenant database (idempotent on the server too).</summary>
        internal Task EnsureIndexesAsync(IMongoDatabase database, CancellationToken cancellationToken = default)
        {
            var key = BlocksContext.GetContext()?.TenantId ?? database.DatabaseNamespace.DatabaseName;
            var ensured = _indexesEnsured.GetOrAdd(key, _ => new Lazy<Task>(() => CreateIndexesAsync(database, cancellationToken)));
            if (ensured.Value.IsFaulted || ensured.Value.IsCanceled)
            {
                // A failed attempt is retried by the next request.
                _indexesEnsured.TryRemove(key, out _);
            }
            return ensured.Value;
        }

        internal static async Task CreateIndexesAsync(IMongoDatabase database, CancellationToken cancellationToken)
        {
            var reviews = database.GetCollection<UilmImportReviewDocument>(ReviewsCollection);
            await reviews.Indexes.CreateOneAsync(new CreateIndexModel<UilmImportReviewDocument>(
                Builders<UilmImportReviewDocument>.IndexKeys.Ascending(r => r.ExpiresAt),
                new CreateIndexOptions { Name = "ExpiresAt_ttl", ExpireAfter = TimeSpan.Zero }), cancellationToken: cancellationToken).ConfigureAwait(false);

            var rows = database.GetCollection<UilmImportReviewKeyDocument>(RowsCollection);
            var keys = Builders<UilmImportReviewKeyDocument>.IndexKeys;
            await rows.Indexes.CreateManyAsync(new[]
            {
                new CreateIndexModel<UilmImportReviewKeyDocument>(keys.Ascending(r => r.ExpiresAt), new CreateIndexOptions { Name = "ExpiresAt_ttl", ExpireAfter = TimeSpan.Zero }),
                new CreateIndexModel<UilmImportReviewKeyDocument>(keys.Ascending(r => r.ReviewId).Ascending(r => r.RowIndex), new CreateIndexOptions { Name = "ReviewId_RowIndex" }),
                new CreateIndexModel<UilmImportReviewKeyDocument>(keys.Ascending(r => r.ReviewId).Ascending(r => r.Status).Ascending(r => r.RowIndex), new CreateIndexOptions { Name = "ReviewId_Status_RowIndex" }),
                new CreateIndexModel<UilmImportReviewKeyDocument>(keys.Ascending(r => r.ReviewId).Ascending(r => r.ModuleName).Ascending(r => r.RowIndex), new CreateIndexOptions { Name = "ReviewId_ModuleName_RowIndex" }),
            }, cancellationToken).ConfigureAwait(false);
        }

        public async Task SaveAsync(UilmImportReviewDocument review, IReadOnlyList<UilmImportReviewKeyDocument> rows, CancellationToken cancellationToken = default)
        {
            var database = Database();
            await EnsureIndexesAsync(database, cancellationToken).ConfigureAwait(false);

            foreach (var batch in rows.Chunk(UilmImportLimits.ReviewRowInsertBatch))
            {
                await Rows(database).InsertManyAsync(batch, new InsertManyOptions { IsOrdered = false }, cancellationToken).ConfigureAwait(false);
            }

            await Reviews(database).InsertOneAsync(review, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        public async Task<UilmImportReviewDocument?> GetAsync(string reviewId, string createdBy, CancellationToken cancellationToken = default)
        {
            var filter = Builders<UilmImportReviewDocument>.Filter.Eq(r => r.ItemId, reviewId)
                & Builders<UilmImportReviewDocument>.Filter.Eq(r => r.CreatedBy, createdBy)
                // The TTL monitor runs about once a minute; an expired review is gone for the caller at once.
                & Builders<UilmImportReviewDocument>.Filter.Gt(r => r.ExpiresAt, DateTime.UtcNow);
            return await Reviews(Database()).Find(filter).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<(long TotalCount, List<UilmImportReviewKeyDocument> Rows)> GetRowsAsync(
            string reviewId, string? status, string? moduleName, string? search, int page, int pageSize, CancellationToken cancellationToken = default)
        {
            var builder = Builders<UilmImportReviewKeyDocument>.Filter;
            var filter = builder.Eq(r => r.ReviewId, reviewId);
            if (!string.IsNullOrEmpty(status))
            {
                filter &= builder.Eq(r => r.Status, status);
            }
            if (moduleName is not null)
            {
                filter &= builder.Eq(r => r.ModuleName, moduleName);
            }
            if (!string.IsNullOrEmpty(search))
            {
                // A literal, case-insensitive substring: regex characters in the search match themselves.
                filter &= builder.Regex(r => r.KeyName, new BsonRegularExpression(Regex.Escape(search), "i"));
            }

            var collection = Rows(Database());
            var total = await collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken).ConfigureAwait(false);
            var rows = await collection.Find(filter)
                .SortBy(r => r.RowIndex)
                .Skip((page - 1) * pageSize)
                .Limit(pageSize)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            return (total, rows);
        }

        public async Task<bool> MarkAppliedAsync(string reviewId, string createdBy, DateTime appliedAt, CancellationToken cancellationToken = default)
        {
            var filter = Builders<UilmImportReviewDocument>.Filter.Eq(r => r.ItemId, reviewId)
                & Builders<UilmImportReviewDocument>.Filter.Eq(r => r.CreatedBy, createdBy)
                & Builders<UilmImportReviewDocument>.Filter.Eq(r => r.AppliedAt, null);
            var update = Builders<UilmImportReviewDocument>.Update.Set(r => r.AppliedAt, appliedAt);
            var result = await Reviews(Database()).UpdateOneAsync(filter, update, cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.ModifiedCount == 1;
        }
    }
}
