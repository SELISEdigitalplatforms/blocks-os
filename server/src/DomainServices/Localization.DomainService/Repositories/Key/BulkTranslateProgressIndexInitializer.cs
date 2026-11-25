using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Collections.Concurrent;

namespace Localization.DomainService.Repositories
{
    /// <summary>
    /// Keeps <c>BulkTranslateProgress</c> documents for <see cref="Retention"/> after their <c>CreateDate</c>
    /// through a TTL index, created once per tenant per process in the background. A failure is only logged
    /// (the batch is still recorded) and the next call for that tenant retries.
    /// </summary>
    public static class BulkTranslateProgressIndexInitializer
    {
        public const string CollectionName = "BulkTranslateProgress";
        public const string CreateDateField = "CreateDate";
        public const string IndexName = "CreateDate_ttl";

        /// <summary>Long enough for broker redeliveries and investigation; a bulk translate finishes within hours.</summary>
        public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

        private static readonly TenantIndexInitializer<BsonDocument> _initializer = new(CollectionName,
            new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending(CreateDateField),
                new CreateIndexOptions { Name = IndexName, ExpireAfter = Retention }));

        private static readonly ConcurrentDictionary<string, Lazy<Task>> _ensured = new();

        public static IReadOnlyList<CreateIndexModel<BsonDocument>> Indexes => _initializer.Indexes;

        /// <summary>
        /// Starts the TTL index check for the tenant the first time it is seen in this process (or after a failed
        /// attempt) and returns that task; later calls for the same tenant return the same task.
        /// </summary>
        public static Task EnsureStarted(string tenantId, IMongoCollection<BsonDocument> collection, ILogger logger)
        {
            if (_ensured.TryGetValue(tenantId, out var existing))
                return existing.Value;

            Lazy<Task> attempt = null!;
            attempt = new Lazy<Task>(() => Task.Run(async () =>
            {
                if (!await EnsureAsync(tenantId, collection, logger))
                {
                    // Only drop this attempt's entry, never one a later retry already added.
                    _ensured.TryRemove(new KeyValuePair<string, Lazy<Task>>(tenantId, attempt));
                }
            }));
            return _ensured.GetOrAdd(tenantId, attempt).Value;
        }

        /// <summary>
        /// Creates the TTL index unless an index on <c>CreateDate</c> exists, then checks that the existing one
        /// expires after <see cref="Retention"/>. A non-TTL or different-TTL index is kept and only logged. Returns
        /// false when the index could not be created or checked (never throws).
        /// </summary>
        public static async Task<bool> EnsureAsync(string tenantId, IMongoCollection<BsonDocument> collection, ILogger logger)
        {
            if (!await _initializer.EnsureAsync(tenantId, collection, logger))
                return false;

            try
            {
                using var cursor = await collection.Indexes.ListAsync();
                var indexes = await cursor.ToListAsync();
                var createDateIndex = indexes.FirstOrDefault(index => index.TryGetValue("key", out var key) && key.IsBsonDocument
                    && TenantIndexInitializer<BsonDocument>.KeySignature(key.AsBsonDocument) == CreateDateField + ":1");
                if (createDateIndex == null)
                    return true;

                var expected = (long)Retention.TotalSeconds;
                long? actual = createDateIndex.TryGetValue("expireAfterSeconds", out var seconds) && seconds.IsNumeric
                    ? seconds.ToInt64()
                    : null;
                if (actual != expected)
                {
                    logger.LogWarning(
                        "{CollectionName} index on {Field} for tenant {TenantId} has expireAfterSeconds {Actual}, expected {Expected}; it is kept, so progress documents are not removed after the retention period",
                        CollectionName, CreateDateField, tenantId, actual?.ToString() ?? "none", expected);
                }
                return true;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not check {CollectionName} TTL index for tenant {TenantId}: {ErrorMessage}", CollectionName, tenantId, ex.Message);
                return false;
            }
        }
    }
}
