using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Blocks.Genesis;
using Localization.DomainService.Services.Import;
using MongoDB.Bson;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace Localization.DomainService.Repositories.Import
{
    /// <summary>What a successful analysis stores on its review (spec #305 §6.2).</summary>
    internal sealed class UilmImportReviewReadyUpdate
    {
        public string Format { get; init; } = string.Empty;
        public string ContentHash { get; init; } = string.Empty;
        public string ReviewFingerprint { get; init; } = string.Empty;
        public UilmImportReviewSummary Summary { get; init; } = new();
        public List<UilmImportReviewModuleDocument> Modules { get; init; } = new();
        public List<string> ImportedLanguages { get; init; } = new();
        public List<string> UnknownLanguages { get; init; } = new();
        public List<UilmImportWarningDocument> Warnings { get; init; } = new();
        public List<string> ExistingModuleIds { get; init; } = new();
        public List<UilmImportReviewNewModuleDocument> NewModules { get; init; } = new();
        public DateTime ReadyAt { get; init; }
    }

    /// <summary>The review store of the Localization key import, in the caller's tenant database (SPEC20 §6.4, #305 §6.2).</summary>
    internal interface IUilmImportReviewRepository
    {
        /// <summary>Stores the rows (in batches), then the review, so a review is never visible without its rows.</summary>
        Task SaveAsync(UilmImportReviewDocument review, IReadOnlyList<UilmImportReviewKeyDocument> rows, CancellationToken cancellationToken = default);

        /// <summary>Stores a new review (without rows).</summary>
        Task CreateAsync(UilmImportReviewDocument review, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes <paramref name="review"/>'s creator's other reviews that are not applied and were created before it
        /// (by <c>(CreatedAt, ItemId)</c>, so of two racing previews the later one survives), and their rows.
        /// Returns how many reviews were deleted.
        /// </summary>
        Task<int> DeleteEarlierOpenReviewsAsync(UilmImportReviewDocument review, CancellationToken cancellationToken = default);

        /// <summary>The review, when it exists, was created by <paramref name="createdBy"/> and has not expired; otherwise null.</summary>
        Task<UilmImportReviewDocument?> GetAsync(string reviewId, string createdBy, CancellationToken cancellationToken = default);

        /// <summary>The review by id whoever created it, when it has not expired (the worker's read).</summary>
        Task<UilmImportReviewDocument?> GetByIdAsync(string reviewId, CancellationToken cancellationToken = default);

        /// <summary>The creator's newest review that is not applied and has not expired, or null.</summary>
        Task<UilmImportReviewDocument?> GetNewestOpenAsync(string createdBy, CancellationToken cancellationToken = default);

        /// <summary>
        /// True while the review exists, has not expired and is still <c>analysing</c>; with <paramref name="runId"/>,
        /// also only while that run owns the analysis (spec F2).
        /// </summary>
        Task<bool> IsAnalysingAsync(string reviewId, string? runId = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// Makes <paramref name="runId"/> the run that owns the review's analysis, while the review is <c>analysing</c>
        /// and not expired; the last run to claim owns it. False when the review was finished or removed meanwhile.
        /// </summary>
        Task<bool> TryClaimAnalysisAsync(string reviewId, string runId, CancellationToken cancellationToken = default);

        /// <summary>Deletes the review's rows that <paramref name="runId"/> did not write (rows without a run included).</summary>
        Task DeleteOtherRunsRowsAsync(string reviewId, string runId, CancellationToken cancellationToken = default);

        /// <summary>Deletes only the rows <paramref name="runId"/> wrote.</summary>
        Task DeleteRunRowsAsync(string reviewId, string runId, CancellationToken cancellationToken = default);

        /// <summary>Inserts one batch of rows (unordered).</summary>
        Task InsertRowsAsync(IReadOnlyCollection<UilmImportReviewKeyDocument> rows, CancellationToken cancellationToken = default);

        /// <summary>Deletes every row of the review (one <c>DeleteMany</c>, index <c>ReviewId_RowIndex</c>).</summary>
        Task DeleteRowsAsync(string reviewId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes the creator's review and its rows unless it is applied. Null when there is no such review (or it
        /// expired); false when it is applied; true when it was deleted.
        /// </summary>
        Task<bool?> DeleteOpenAsync(string reviewId, string createdBy, CancellationToken cancellationToken = default);

        /// <summary>
        /// <c>analysing -> ready</c> with the comparison; false when the review is no longer analysing (or gone), or its
        /// analysis timeout has passed, or (with <paramref name="runId"/>) another run claimed it.
        /// </summary>
        Task<bool> TryMarkReadyAsync(string reviewId, UilmImportReviewReadyUpdate ready, DateTime expiresAt, string? runId = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// <c>analysing -> failed</c>; false when the review is no longer analysing (or gone), or (with
        /// <paramref name="runId"/>) another run claimed it.
        /// </summary>
        Task<bool> TryMarkFailedAsync(string reviewId, string errorCode, IReadOnlyList<UilmImportProblem>? problems, DateTime failedAt, DateTime expiresAt, string? runId = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// One page of the review's rows, sorted by row index, with the total of the filtered rows. With
        /// <paramref name="runId"/> (the review's <c>AnalysisRunId</c>) only that run's rows; without, every row (reviews
        /// stored before run claims).
        /// </summary>
        Task<(long TotalCount, List<UilmImportReviewKeyDocument> Rows)> GetRowsAsync(
            string reviewId, string? runId, string? status, string? moduleName, string? search, int page, int pageSize, CancellationToken cancellationToken = default);

        /// <summary>
        /// The next <paramref name="limit"/> rows with one of <paramref name="statuses"/> after row index
        /// <paramref name="afterRowIndex"/>, sorted by row index. <paramref name="identityOnly"/> projects the fields the
        /// fingerprint needs (ModuleId, NewModuleName, KeyName, RowIndex). With <paramref name="runId"/> only that run's rows.
        /// </summary>
        Task<List<UilmImportReviewKeyDocument>> GetRowsAfterAsync(
            string reviewId, string? runId, IReadOnlyCollection<string> statuses, int afterRowIndex, int limit, bool identityOnly, CancellationToken cancellationToken = default);

        /// <summary>
        /// Sets AppliedAt (and ExpiresAt = AppliedAt + lifetime) only while it is still null and the review is ready.
        /// False when another request applied the review first.
        /// </summary>
        Task<bool> MarkAppliedAsync(string reviewId, string createdBy, DateTime appliedAt, CancellationToken cancellationToken = default);

        /// <summary>
        /// Undoes <see cref="MarkAppliedAsync"/> when the import could not be queued (spec F3): clears AppliedAt and puts
        /// ExpiresAt back, only while AppliedAt is still <paramref name="appliedAt"/>. False when it was not (another
        /// apply won, or the review is gone).
        /// </summary>
        Task<bool> TryClearAppliedAsync(string reviewId, string createdBy, DateTime appliedAt, DateTime restoreExpiresAt, CancellationToken cancellationToken = default);
    }

    internal sealed partial class UilmImportReviewRepository : IUilmImportReviewRepository
    {
        public const string ReviewsCollection = "UilmImportReviews";
        public const string RowsCollection = "UilmImportReviewKeys";

        /// <summary>The unique index of the rows of one analysis run (spec F2); partial, so rows without a run are outside it.</summary>
        public const string RunRowIndexName = "ReviewId_RunId_RowIndex_unique";

        private readonly IDbContextProvider _dbContextProvider;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger? _logger;
        private readonly ConcurrentDictionary<string, Lazy<Task>> _indexesEnsured = new(StringComparer.Ordinal);

        public UilmImportReviewRepository(IDbContextProvider dbContextProvider, TimeProvider? timeProvider = null, ILogger<UilmImportReviewRepository>? logger = null)
        {
            _dbContextProvider = dbContextProvider;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _logger = logger;
        }

        private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

        private IMongoDatabase Database() => _dbContextProvider.GetDatabase(BlocksContext.GetContext()?.TenantId ?? "");

        private static IMongoCollection<UilmImportReviewDocument> Reviews(IMongoDatabase database) => database.GetCollection<UilmImportReviewDocument>(ReviewsCollection);

        private static IMongoCollection<UilmImportReviewKeyDocument> Rows(IMongoDatabase database) => database.GetCollection<UilmImportReviewKeyDocument>(RowsCollection);

        private static FilterDefinitionBuilder<UilmImportReviewDocument> ReviewFilter => Builders<UilmImportReviewDocument>.Filter;

        /// <summary>The review's status is <c>analysing</c>.</summary>
        private static FilterDefinition<UilmImportReviewDocument> IsAnalysing => ReviewFilter.Eq(r => r.Status, UilmImportReviewStatus.Analysing);

        /// <summary>The review is ready: <c>ready</c>, or stored before the background analysis (no status).</summary>
        private static FilterDefinition<UilmImportReviewDocument> IsReady =>
            ReviewFilter.Eq(r => r.Status, UilmImportReviewStatus.Ready) | ReviewFilter.Eq(r => r.Status, null);

        /// <summary>Creates the TTL and lookup indexes once per tenant database (idempotent on the server too).</summary>
        internal Task EnsureIndexesAsync(IMongoDatabase database, CancellationToken cancellationToken = default)
        {
            var key = BlocksContext.GetContext()?.TenantId ?? database.DatabaseNamespace.DatabaseName;
            var ensured = _indexesEnsured.GetOrAdd(key, _ => new Lazy<Task>(() => CreateIndexesAsync(database, cancellationToken, _logger)));
            if (ensured.Value.IsFaulted || ensured.Value.IsCanceled)
            {
                // A failed attempt is retried by the next request.
                _indexesEnsured.TryRemove(key, out _);
            }
            return ensured.Value;
        }

        internal static async Task CreateIndexesAsync(IMongoDatabase database, CancellationToken cancellationToken, ILogger? logger = null)
        {
            var reviews = database.GetCollection<UilmImportReviewDocument>(ReviewsCollection);
            var reviewKeys = Builders<UilmImportReviewDocument>.IndexKeys;
            await reviews.Indexes.CreateManyAsync(new[]
            {
                new CreateIndexModel<UilmImportReviewDocument>(reviewKeys.Ascending(r => r.ExpiresAt), new CreateIndexOptions { Name = "ExpiresAt_ttl", ExpireAfter = TimeSpan.Zero }),
                // The caller's open reviews: the open-review lookup and the replace of a preview.
                new CreateIndexModel<UilmImportReviewDocument>(reviewKeys.Ascending(r => r.CreatedBy).Ascending(r => r.AppliedAt).Ascending(r => r.CreatedAt), new CreateIndexOptions { Name = "CreatedBy_AppliedAt_CreatedAt" }),
            }, cancellationToken).ConfigureAwait(false);

            var rows = database.GetCollection<UilmImportReviewKeyDocument>(RowsCollection);
            var keys = Builders<UilmImportReviewKeyDocument>.IndexKeys;
            await rows.Indexes.CreateManyAsync(new[]
            {
                new CreateIndexModel<UilmImportReviewKeyDocument>(keys.Ascending(r => r.ExpiresAt), new CreateIndexOptions { Name = "ExpiresAt_ttl", ExpireAfter = TimeSpan.Zero }),
                new CreateIndexModel<UilmImportReviewKeyDocument>(keys.Ascending(r => r.ReviewId).Ascending(r => r.RowIndex), new CreateIndexOptions { Name = "ReviewId_RowIndex" }),
                new CreateIndexModel<UilmImportReviewKeyDocument>(keys.Ascending(r => r.ReviewId).Ascending(r => r.Status).Ascending(r => r.RowIndex), new CreateIndexOptions { Name = "ReviewId_Status_RowIndex" }),
                new CreateIndexModel<UilmImportReviewKeyDocument>(keys.Ascending(r => r.ReviewId).Ascending(r => r.ModuleName).Ascending(r => r.RowIndex), new CreateIndexOptions { Name = "ReviewId_ModuleName_RowIndex" }),
            }, cancellationToken).ConfigureAwait(false);

            // One row per row index within a run. Rows without RunId (stored before run claims) are outside the partial
            // filter, so existing data cannot fail the build; a failure is logged and never fails the preview.
            try
            {
                await rows.Indexes.CreateOneAsync(
                    new CreateIndexModel<UilmImportReviewKeyDocument>(
                        keys.Ascending(r => r.ReviewId).Ascending(r => r.RunId).Ascending(r => r.RowIndex),
                        new CreateIndexOptions<UilmImportReviewKeyDocument>
                        {
                            Name = RunRowIndexName,
                            Unique = true,
                            PartialFilterExpression = Builders<UilmImportReviewKeyDocument>.Filter.Type(r => r.RunId, BsonType.String),
                        }),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is MongoException or TimeoutException)
            {
                if (logger is not null)
                {
                    LogRunIndexFailed(logger, ex);
                }
            }
        }

        [LoggerMessage(Level = LogLevel.Error, Message = "UilmImportReviews: the index " + RunRowIndexName + " could not be created; reviews still work without it")]
        private static partial void LogRunIndexFailed(ILogger logger, Exception exception);

        private static FilterDefinitionBuilder<UilmImportReviewKeyDocument> RowFilter => Builders<UilmImportReviewKeyDocument>.Filter;

        /// <summary>The review's rows; with <paramref name="runId"/> only that run's.</summary>
        private static FilterDefinition<UilmImportReviewKeyDocument> RowsOf(string reviewId, string? runId) =>
            runId is null
                ? RowFilter.Eq(r => r.ReviewId, reviewId)
                : RowFilter.Eq(r => r.ReviewId, reviewId) & RowFilter.Eq(r => r.RunId, runId);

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

        public async Task CreateAsync(UilmImportReviewDocument review, CancellationToken cancellationToken = default)
        {
            var database = Database();
            await EnsureIndexesAsync(database, cancellationToken).ConfigureAwait(false);
            await Reviews(database).InsertOneAsync(review, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        public async Task<int> DeleteEarlierOpenReviewsAsync(UilmImportReviewDocument review, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(review);
            var database = Database();
            var earlier = ReviewFilter.Eq(r => r.CreatedBy, review.CreatedBy)
                & ReviewFilter.Eq(r => r.AppliedAt, null)
                & ReviewFilter.Ne(r => r.ItemId, review.ItemId)
                & (ReviewFilter.Lt(r => r.CreatedAt, review.CreatedAt)
                   | (ReviewFilter.Eq(r => r.CreatedAt, review.CreatedAt) & ReviewFilter.Lt(r => r.ItemId, review.ItemId)));
            var ids = await Reviews(database).Find(earlier).Project(r => r.ItemId).ToListAsync(cancellationToken).ConfigureAwait(false);
            // Only reviews that are still not applied: an apply that won meanwhile keeps its review and its rows (the
            // worker writes from them), so a review's rows go only when this call removed it. Usually one review.
            var removed = 0;
            foreach (var id in ids)
            {
                var deleted = await Reviews(database).DeleteOneAsync(earlier & ReviewFilter.Eq(r => r.ItemId, id), cancellationToken).ConfigureAwait(false);
                if (deleted.DeletedCount == 1)
                {
                    await Rows(database).DeleteManyAsync(Builders<UilmImportReviewKeyDocument>.Filter.Eq(r => r.ReviewId, id), cancellationToken).ConfigureAwait(false);
                    removed++;
                }
            }
            return removed;
        }

        public async Task<UilmImportReviewDocument?> GetAsync(string reviewId, string createdBy, CancellationToken cancellationToken = default)
        {
            var filter = ReviewFilter.Eq(r => r.ItemId, reviewId)
                & ReviewFilter.Eq(r => r.CreatedBy, createdBy)
                // The TTL monitor runs about once a minute; an expired review is gone for the caller at once.
                & ReviewFilter.Gt(r => r.ExpiresAt, UtcNow);
            return await Reviews(Database()).Find(filter).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<UilmImportReviewDocument?> GetByIdAsync(string reviewId, CancellationToken cancellationToken = default)
        {
            var filter = ReviewFilter.Eq(r => r.ItemId, reviewId) & ReviewFilter.Gt(r => r.ExpiresAt, UtcNow);
            return await Reviews(Database()).Find(filter).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<UilmImportReviewDocument?> GetNewestOpenAsync(string createdBy, CancellationToken cancellationToken = default)
        {
            var filter = ReviewFilter.Eq(r => r.CreatedBy, createdBy)
                & ReviewFilter.Eq(r => r.AppliedAt, null)
                & ReviewFilter.Gt(r => r.ExpiresAt, UtcNow);
            return await Reviews(Database()).Find(filter)
                .SortByDescending(r => r.CreatedAt).ThenByDescending(r => r.ItemId)
                .Limit(1)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<bool> IsAnalysingAsync(string reviewId, string? runId = null, CancellationToken cancellationToken = default)
        {
            var filter = ReviewFilter.Eq(r => r.ItemId, reviewId) & IsAnalysing & ReviewFilter.Gt(r => r.ExpiresAt, UtcNow);
            if (runId is not null)
            {
                filter &= ReviewFilter.Eq(r => r.AnalysisRunId, runId);
            }
            return await Reviews(Database()).Find(filter).Limit(1).CountDocumentsAsync(cancellationToken).ConfigureAwait(false) > 0;
        }

        public async Task<bool> TryClaimAnalysisAsync(string reviewId, string runId, CancellationToken cancellationToken = default)
        {
            var filter = ReviewFilter.Eq(r => r.ItemId, reviewId) & IsAnalysing & ReviewFilter.Gt(r => r.ExpiresAt, UtcNow);
            var update = Builders<UilmImportReviewDocument>.Update.Set(r => r.AnalysisRunId, runId);
            var result = await Reviews(Database()).UpdateOneAsync(filter, update, cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.ModifiedCount == 1;
        }

        public Task DeleteOtherRunsRowsAsync(string reviewId, string runId, CancellationToken cancellationToken = default) =>
            // Ne also matches rows without RunId.
            Rows(Database()).DeleteManyAsync(RowFilter.Eq(r => r.ReviewId, reviewId) & RowFilter.Ne(r => r.RunId, runId), cancellationToken);

        public Task DeleteRunRowsAsync(string reviewId, string runId, CancellationToken cancellationToken = default) =>
            Rows(Database()).DeleteManyAsync(RowsOf(reviewId, runId), cancellationToken);

        public async Task InsertRowsAsync(IReadOnlyCollection<UilmImportReviewKeyDocument> rows, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(rows);
            if (rows.Count == 0)
            {
                return;
            }
            await Rows(Database()).InsertManyAsync(rows, new InsertManyOptions { IsOrdered = false }, cancellationToken).ConfigureAwait(false);
        }

        public Task DeleteRowsAsync(string reviewId, CancellationToken cancellationToken = default) =>
            Rows(Database()).DeleteManyAsync(Builders<UilmImportReviewKeyDocument>.Filter.Eq(r => r.ReviewId, reviewId), cancellationToken);

        public async Task<bool?> DeleteOpenAsync(string reviewId, string createdBy, CancellationToken cancellationToken = default)
        {
            var database = Database();
            var owned = ReviewFilter.Eq(r => r.ItemId, reviewId)
                & ReviewFilter.Eq(r => r.CreatedBy, createdBy)
                & ReviewFilter.Gt(r => r.ExpiresAt, UtcNow);
            var deleted = await Reviews(database).DeleteOneAsync(owned & ReviewFilter.Eq(r => r.AppliedAt, null), cancellationToken).ConfigureAwait(false);
            if (deleted.DeletedCount == 1)
            {
                await Rows(database).DeleteManyAsync(Builders<UilmImportReviewKeyDocument>.Filter.Eq(r => r.ReviewId, reviewId), cancellationToken).ConfigureAwait(false);
                return true;
            }

            // Not deleted: applied (still there) or no such review.
            return await Reviews(database).Find(owned).Limit(1).CountDocumentsAsync(cancellationToken).ConfigureAwait(false) > 0 ? false : null;
        }

        public async Task<bool> TryMarkReadyAsync(string reviewId, UilmImportReviewReadyUpdate ready, DateTime expiresAt, string? runId = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(ready);
            var update = Builders<UilmImportReviewDocument>.Update
                .Set(r => r.Status, UilmImportReviewStatus.Ready)
                .Set(r => r.Format, ready.Format)
                .Set(r => r.ContentHash, ready.ContentHash)
                .Set(r => r.ReviewFingerprint, ready.ReviewFingerprint)
                .Set(r => r.Summary, ready.Summary)
                .Set(r => r.Modules, ready.Modules)
                .Set(r => r.ImportedLanguages, ready.ImportedLanguages)
                .Set(r => r.UnknownLanguages, ready.UnknownLanguages)
                .Set(r => r.Warnings, ready.Warnings)
                .Set(r => r.ExistingModuleIds, ready.ExistingModuleIds)
                .Set(r => r.NewModules, ready.NewModules)
                .Set(r => r.ReadyAt, ready.ReadyAt)
                .Set(r => r.ExpiresAt, expiresAt);
            // An analysis that finishes after its timeout has failed, whether or not a read noticed it yet.
            var inTime = ReviewFilter.Gt(r => r.CreatedAt, UtcNow - UilmImportLimits.AnalysisTimeout);
            var result = await Reviews(Database()).UpdateOneAsync(ReviewFilter.Eq(r => r.ItemId, reviewId) & IsAnalysing & inTime & OwnedBy(runId), update, cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.ModifiedCount == 1;
        }

        /// <summary>With a run id, only while that run owns the analysis; without, any review.</summary>
        private static FilterDefinition<UilmImportReviewDocument> OwnedBy(string? runId) =>
            runId is null ? ReviewFilter.Empty : ReviewFilter.Eq(r => r.AnalysisRunId, runId);

        public async Task<bool> TryMarkFailedAsync(string reviewId, string errorCode, IReadOnlyList<UilmImportProblem>? problems, DateTime failedAt, DateTime expiresAt, string? runId = null, CancellationToken cancellationToken = default)
        {
            var update = Builders<UilmImportReviewDocument>.Update
                .Set(r => r.Status, UilmImportReviewStatus.Failed)
                .Set(r => r.ErrorCode, errorCode)
                .Set(r => r.Problems, problems is { Count: > 0 } ? problems.Take(UilmImportLimits.MaxProblems).ToList() : null)
                .Set(r => r.FailedAt, failedAt)
                .Set(r => r.ExpiresAt, expiresAt);
            var result = await Reviews(Database()).UpdateOneAsync(ReviewFilter.Eq(r => r.ItemId, reviewId) & IsAnalysing & OwnedBy(runId), update, cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.ModifiedCount == 1;
        }

        public async Task<(long TotalCount, List<UilmImportReviewKeyDocument> Rows)> GetRowsAsync(
            string reviewId, string? runId, string? status, string? moduleName, string? search, int page, int pageSize, CancellationToken cancellationToken = default)
        {
            var builder = Builders<UilmImportReviewKeyDocument>.Filter;
            var filter = RowsOf(reviewId, runId);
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

        public async Task<List<UilmImportReviewKeyDocument>> GetRowsAfterAsync(
            string reviewId, string? runId, IReadOnlyCollection<string> statuses, int afterRowIndex, int limit, bool identityOnly, CancellationToken cancellationToken = default)
        {
            var builder = Builders<UilmImportReviewKeyDocument>.Filter;
            var filter = RowsOf(reviewId, runId) & builder.Gt(r => r.RowIndex, afterRowIndex) & builder.In(r => r.Status, statuses);
            var find = Rows(Database()).Find(filter).SortBy(r => r.RowIndex).Limit(limit);
            if (identityOnly)
            {
                find = find.Project<UilmImportReviewKeyDocument>(Builders<UilmImportReviewKeyDocument>.Projection
                    .Include(r => r.RowIndex)
                    .Include(r => r.ModuleId)
                    .Include(r => r.NewModuleName)
                    .Include(r => r.KeyName));
            }
            return await find.ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<bool> MarkAppliedAsync(string reviewId, string createdBy, DateTime appliedAt, CancellationToken cancellationToken = default)
        {
            var filter = ReviewFilter.Eq(r => r.ItemId, reviewId)
                & ReviewFilter.Eq(r => r.CreatedBy, createdBy)
                & ReviewFilter.Eq(r => r.AppliedAt, null)
                & IsReady;
            var update = Builders<UilmImportReviewDocument>.Update
                .Set(r => r.AppliedAt, appliedAt)
                .Set(r => r.ExpiresAt, appliedAt.Add(UilmImportLimits.ReviewLifetime));
            var result = await Reviews(Database()).UpdateOneAsync(filter, update, cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.ModifiedCount == 1;
        }

        public async Task<bool> TryClearAppliedAsync(string reviewId, string createdBy, DateTime appliedAt, DateTime restoreExpiresAt, CancellationToken cancellationToken = default)
        {
            var filter = ReviewFilter.Eq(r => r.ItemId, reviewId)
                & ReviewFilter.Eq(r => r.CreatedBy, createdBy)
                & ReviewFilter.Eq(r => r.AppliedAt, appliedAt);
            var update = Builders<UilmImportReviewDocument>.Update
                .Set(r => r.AppliedAt, null)
                .Set(r => r.ExpiresAt, restoreExpiresAt);
            var result = await Reviews(Database()).UpdateOneAsync(filter, update, cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.ModifiedCount == 1;
        }
    }
}
