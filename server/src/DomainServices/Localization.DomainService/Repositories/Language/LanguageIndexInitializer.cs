using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Localization.DomainService.Repositories
{
    /// <summary>
    /// Ensures the unique indexes that keep a tenant's language list consistent: one row per code, one row per
    /// name (both case-insensitive) and at most one default language.
    /// </summary>
    /// <remarks>
    /// Each index is created on its own, so one that cannot be built (legacy duplicates, a conflicting index)
    /// does not block the others. A skipped index is logged and retried on the next language write; once all
    /// three exist the tenant is cached for the life of the process. Nothing here throws to the caller.
    /// The first ensure for a tenant costs at most four commands: one index listing plus up to three creates.
    /// Violating data is only counted after a create was refused, to name the reason in the warning.
    /// </remarks>
    public static class LanguageIndexInitializer
    {
        public const string CodeIndexName = "ux_Language_Code";
        public const string NameIndexName = "ux_Language_Name";
        public const string DefaultIndexName = "ux_Language_IsDefault";

        private const string _codeField = nameof(BlocksLanguage.LanguageCode);
        private const string _nameField = nameof(BlocksLanguage.LanguageName);
        private const string _defaultField = nameof(BlocksLanguage.IsDefault);

        private const int _duplicateKeyCode = 11000;
        private const int _indexOptionsConflictCode = 85;
        private const int _indexKeySpecsConflictCode = 86;

        /// <summary>The collation shared by the code and name indexes and by the service's conflict checks.</summary>
        public static Collation CaseInsensitive { get; } = new("en", strength: CollationStrength.Secondary);

        // Only tenants where all three indexes are confirmed are cached, so a skipped index is retried.
        private static readonly ConcurrentDictionary<string, bool> _ensuredTenants = new();

        public static IReadOnlyList<CreateIndexModel<BsonDocument>> Indexes { get; } = new[]
        {
            CaseInsensitiveUnique(CodeIndexName, _codeField),
            CaseInsensitiveUnique(NameIndexName, _nameField),
            new CreateIndexModel<BsonDocument>(
                new BsonDocument(_defaultField, 1),
                new CreateIndexOptions<BsonDocument>
                {
                    Name = DefaultIndexName,
                    Unique = true,
                    PartialFilterExpression = new BsonDocument(_defaultField, true),
                }),
        };

        /// <summary>Forgets every cached tenant. Tests use it to start from a known state.</summary>
        public static void ClearCache() => _ensuredTenants.Clear();

        /// <summary>
        /// Creates the missing language indexes for the tenant. Returns true when all three exist.
        /// </summary>
        public static async Task<bool> EnsureAsync(string tenantId, IMongoCollection<BsonDocument> collection, ILogger logger)
        {
            ArgumentNullException.ThrowIfNull(collection);
            ArgumentNullException.ThrowIfNull(logger);

            if (_ensuredTenants.ContainsKey(tenantId))
            {
                return true;
            }

            HashSet<string> existing;
            try
            {
                using var cursor = await collection.Indexes.ListAsync();
                existing = (await cursor.ToListAsync())
                    .Select(index => index.GetValue("name", BsonNull.Value))
                    .Where(name => name.IsString)
                    .Select(name => name.AsString)
                    .ToHashSet(StringComparer.Ordinal);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Language indexes not checked for tenant {TenantId}; they are retried on the next language write", tenantId);
                return false;
            }

            var allPresent = true;
            foreach (var model in Indexes)
            {
                var name = model.Options.Name;
                if (existing.Contains(name))
                {
                    continue;
                }

                allPresent &= await TryCreateAsync(tenantId, collection, model, logger);
            }

            if (allPresent)
            {
                _ensuredTenants.TryAdd(tenantId, true);
            }

            return allPresent;
        }

        private static CreateIndexModel<BsonDocument> CaseInsensitiveUnique(string indexName, string field) => new(
            new BsonDocument(field, 1),
            new CreateIndexOptions<BsonDocument>
            {
                Name = indexName,
                Unique = true,
                Collation = CaseInsensitive,
                PartialFilterExpression = new BsonDocument(field, new BsonDocument("$type", "string")),
            });

        private static async Task<bool> TryCreateAsync(
            string tenantId, IMongoCollection<BsonDocument> collection, CreateIndexModel<BsonDocument> model, ILogger logger)
        {
            var indexName = model.Options.Name;
            try
            {
                await collection.Indexes.CreateOneAsync(model);
                return true;
            }
            catch (MongoCommandException ex) when (ex.Code == _duplicateKeyCode)
            {
                var reason = await DescribeViolationAsync(collection, indexName);
                if (reason != null)
                {
                    logger.LogWarning(
                        "Unique index {IndexName} not created for tenant {TenantId}: the tenant has {Reason}. The index is retried on the next language write.",
                        indexName, tenantId, reason);
                }
                else
                {
                    logger.LogWarning(ex,
                        "Unique index {IndexName} not created for tenant {TenantId}: conflicting languages were written while it was being built. The index is retried on the next language write.",
                        indexName, tenantId);
                }
            }
            catch (MongoCommandException ex) when (ex.Code is _indexOptionsConflictCode or _indexKeySpecsConflictCode)
            {
                logger.LogWarning(ex,
                    "Unique index {IndexName} not created for tenant {TenantId}: an index with the same keys or name but other options already exists ({ErrorCode}). Manual review required.",
                    indexName, tenantId, ex.Code);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Unique index {IndexName} not created for tenant {TenantId}. The index is retried on the next language write.",
                    indexName, tenantId);
            }

            return false;
        }

        /// <summary>
        /// The reason an index cannot be built, in the index's own terms, or null when the data allows it.
        /// Never includes stored values.
        /// </summary>
        private static async Task<string?> DescribeViolationAsync(IMongoCollection<BsonDocument> collection, string indexName)
        {
            try
            {
                if (indexName == DefaultIndexName)
                {
                    var defaults = await collection.CountDocumentsAsync(new BsonDocument(_defaultField, true));
                    return defaults > 1 ? $"{defaults} default languages" : null;
                }

                var (field, label) = indexName == CodeIndexName ? (_codeField, "language codes") : (_nameField, "language names");
                var groups = await CountCaseInsensitiveDuplicateGroupsAsync(collection, field);
                return groups > 0 ? $"{groups} groups of case-insensitively equal {label}" : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Groups of two or more string values of <paramref name="field"/> that are equal under <see cref="CaseInsensitive"/>.</summary>
        public static async Task<long> CountCaseInsensitiveDuplicateGroupsAsync(IMongoCollection<BsonDocument> collection, string field)
        {
            ArgumentNullException.ThrowIfNull(collection);

            PipelineDefinition<BsonDocument, BsonDocument> pipeline = new[]
            {
                new BsonDocument("$match", new BsonDocument(field, new BsonDocument("$type", "string"))),
                new BsonDocument("$group", new BsonDocument { { "_id", "$" + field }, { "n", new BsonDocument("$sum", 1) } }),
                new BsonDocument("$match", new BsonDocument("n", new BsonDocument("$gt", 1))),
                new BsonDocument("$count", "groups"),
            };

            using var cursor = await collection.AggregateAsync(pipeline, new AggregateOptions { Collation = CaseInsensitive });
            var result = await cursor.FirstOrDefaultAsync();
            return result == null ? 0 : result["groups"].ToInt64();
        }
    }
}
