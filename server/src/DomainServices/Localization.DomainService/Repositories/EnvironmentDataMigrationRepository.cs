using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Entities;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Localization.DomainService.Repositories
{
    public class EnvironmentDataMigrationRepository : IEnvironmentDataMigrationRepository
    {
        private readonly IDbContextProvider _dbContextProvider;
        private const string _modulesCollectionName = "BlocksLanguageModules";
        private const string _keysCollectionName = "BlocksLanguageKeys";
        private const string _glossariesCollectionName = "BlocksGlossaries";

        public EnvironmentDataMigrationRepository(IDbContextProvider dbContextProvider)
        {
            _dbContextProvider = dbContextProvider;
        }

        public async Task<List<BlocksLanguageModule>> GetAllModulesAsync(string tenantId)
        {
            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageModule>(_modulesCollectionName);
            return await collection.Find(_ => true).ToListAsync();
        }

        public async Task<List<BlocksLanguageKey>> GetAllKeysAsync(string tenantId)
        {
            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageKey>(_keysCollectionName);
            return await collection.Find(_ => true).ToListAsync();
        }

        public async Task<List<SourceKeyRef>> GetKeyRefsAsync(string tenantId)
        {
            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageKey>(_keysCollectionName);

            // Only the fields needed to pick and order the keys, so the list stays small for large projects.
            var projection = Builders<BlocksLanguageKey>.Projection
                .Include(k => k.ItemId)
                .Include(k => k.ModuleId)
                .Include(k => k.KeyName)
                .Include(k => k.LastUpdateDate);

            var refs = new List<SourceKeyRef>();
            await collection
                .Find(FilterDefinition<BlocksLanguageKey>.Empty, new FindOptions { BatchSize = EnvironmentDataMigrationLimits.BatchSize })
                .Sort(Builders<BlocksLanguageKey>.Sort.Ascending(k => k.ItemId))
                .Project<BlocksLanguageKey>(projection)
                .ForEachAsync(k => refs.Add(new SourceKeyRef(k.ItemId, k.ModuleId, k.KeyName, k.LastUpdateDate)))
                .ConfigureAwait(false);
            return refs;
        }

        public async Task<List<BlocksLanguageKey>> GetExistingKeysByItemIdsAsync(List<string> itemIds, string tenantId)
        {
            if (!itemIds.Any()) return new List<BlocksLanguageKey>();

            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageKey>(_keysCollectionName);
            var filter = Builders<BlocksLanguageKey>.Filter.In(k => k.ItemId, itemIds);
            return await collection.Find(filter).ToListAsync();
        }

        public async Task UpdateMigrationTrackerAsync(string trackerId, ServiceMigrationStatus LanguageServiceStatus)
        {
            // Trackers belong to the initiating tenant carried in the message envelope,
            // which can differ from both the source and destination environments.
            var ownerTenantId = BlocksContext.GetContext()?.TenantId;
            if (string.IsNullOrWhiteSpace(ownerTenantId))
                throw new InvalidOperationException("A migration tracker owner tenant is required.");
            var database = _dbContextProvider.GetDatabase(ownerTenantId);
            var collection = database.GetCollection<MigrationTracker>("MigrationTrackers");

            var filter = Builders<MigrationTracker>.Filter.Eq(t => t.ItemId, trackerId);

            var update = Builders<MigrationTracker>.Update
                .Set(t => t.LastUpdateDate, DateTime.UtcNow)
                .Set("LanguageService.IsCompleted", LanguageServiceStatus.IsCompleted)
                .Set("LanguageService.CompletedAt", LanguageServiceStatus.CompletedAt)
                .Set("LanguageService.ErrorMessage", LanguageServiceStatus.ErrorMessage);

            await collection.UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true });
        }

        public async Task BulkUpsertModulesAsync(List<BlocksLanguageModule> modules, string tenantId, bool shouldOverwrite)
        {
            if (!modules.Any()) return;

            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageModule>(_modulesCollectionName);

            if (shouldOverwrite)
            {
                // Replace existing + insert new
                var bulkOps = modules.Select(module =>
                {
                    var filter = Builders<BlocksLanguageModule>.Filter.Eq(m => m.ItemId, module.ItemId);
                    return new ReplaceOneModel<BlocksLanguageModule>(filter, module) { IsUpsert = true };
                }).ToList();

                await collection.BulkWriteAsync(bulkOps);
            }
            else
            {
                // Only insert new (use $setOnInsert to avoid overwriting existing data)
                var bulkOps = modules.Select(module =>
                {
                    var filter = Builders<BlocksLanguageModule>.Filter.Eq(m => m.ItemId, module.ItemId);
                    var update = Builders<BlocksLanguageModule>.Update
                        .SetOnInsert(m => m.ItemId, module.ItemId)
                        .SetOnInsert(m => m.ModuleName, module.ModuleName)
                        .SetOnInsert(m => m.Name, module.Name)
                        .SetOnInsert(m => m.CreateDate, module.CreateDate)
                        .SetOnInsert(m => m.LastUpdateDate, module.LastUpdateDate)
                        .SetOnInsert(m => m.TenantId, module.TenantId)
                        .SetOnInsert(m => m.CreatedBy, module.CreatedBy)
                        .SetOnInsert(m => m.LastUpdatedBy, module.LastUpdatedBy);

                    return new UpdateOneModel<BlocksLanguageModule>(filter, update) { IsUpsert = true };
                }).ToList();

                await collection.BulkWriteAsync(bulkOps);
            }
        }

        public async Task<BulkUpsertResult> BulkUpsertKeysAsync(List<BlocksLanguageKey> keys, List<BlocksLanguageKey> existingTargetKeys, string tenantId, bool shouldOverwrite)
        {
            var result = new BulkUpsertResult();
            if (!keys.Any()) return result;

            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageKey>(_keysCollectionName);

            // Create a dictionary for quick lookup of existing keys by ItemId
            var existingKeysDict = existingTargetKeys?.ToDictionary(k => k.ItemId, k => k) ?? new Dictionary<string, BlocksLanguageKey>();

            if (shouldOverwrite)
            {
                var targetGlossaryIds = await ExistingGlossaryIdsAsync(database, keys.Where(k => !existingKeysDict.ContainsKey(k.ItemId)));

                // Merge resources and replace existing + insert new
                var keysToUpsert = keys.Select(key =>
                {
                    existingKeysDict.TryGetValue(key.ItemId, out var existingKey);
                    if (existingKey != null && existingKey.Resources != null && key.Resources != null)
                    {
                        // Merge resources: new resources override existing ones by culture, remaining existing resources are kept
                        key.Resources = MergeResources(existingKey.Resources, key.Resources);
                    }
                    KeepTargetGlossaryData(key, existingKey, targetGlossaryIds);
                    return key;
                }).ToList();

                var bulkOps = keysToUpsert.Select(key =>
                {
                    var filter = Builders<BlocksLanguageKey>.Filter.Eq(k => k.ItemId, key.ItemId);
                    return new ReplaceOneModel<BlocksLanguageKey>(filter, key) { IsUpsert = true };
                }).ToList();

                var bulkResult = await collection.BulkWriteAsync(bulkOps);
                
                // When shouldOverwrite is true, all keys are considered "upserted" for timeline purposes
                result.UpsertedKeys = keysToUpsert.ToList();
                result.InsertedKeys = keysToUpsert.Where(k => bulkResult.Upserts.Any(u => u.Id == k.ItemId)).ToList();
                result.UpdatedKeys = keysToUpsert.Except(result.InsertedKeys).ToList();
            }
            else
            {
                // Get existing keys first to determine what will actually be inserted
                var keyIds = keys.Select(k => k.ItemId).ToList();
                var existingKeys = await GetExistingKeysByItemIdsAsync(keyIds, tenantId);
                var existingKeyIds = existingKeys.Select(k => k.ItemId).ToHashSet();
                
                // Only keys that don't exist will be inserted
                var keysToInsert = keys.Where(k => !existingKeyIds.Contains(k.ItemId)).ToList();
                
                if (keysToInsert.Any())
                {
                    var targetGlossaryIds = await ExistingGlossaryIdsAsync(database, keysToInsert);
                    // Only insert new (use $setOnInsert to avoid overwriting existing data)
                    var bulkOps = keys.Select(key =>
                    {
                        var filter = Builders<BlocksLanguageKey>.Filter.Eq(k => k.ItemId, key.ItemId);
                        var update = Builders<BlocksLanguageKey>.Update
                            .SetOnInsert(k => k.ItemId, key.ItemId)
                            .SetOnInsert(k => k.KeyName, key.KeyName)
                            .SetOnInsert(k => k.ModuleId, key.ModuleId)
                            .SetOnInsert(k => k.Value, key.Value)
                            .SetOnInsert(k => k.Resources, key.Resources)
                            .SetOnInsert(k => k.Routes, key.Routes)
                            .SetOnInsert(k => k.IsPartiallyTranslated, key.IsPartiallyTranslated)
                            .SetOnInsert(k => k.GlossaryIds, TargetGlossaryIds(key, targetGlossaryIds))
                            .SetOnInsert(k => k.GlossaryViolations, TargetGlossaryViolations(key, targetGlossaryIds))
                            .SetOnInsert(k => k.CreateDate, key.CreateDate)
                            .SetOnInsert(k => k.LastUpdateDate, key.LastUpdateDate)
                            .SetOnInsert(k => k.TenantId, key.TenantId)
                            .SetOnInsert(k => k.CreatedBy, key.CreatedBy)
                            .SetOnInsert(k => k.LastUpdatedBy, key.LastUpdatedBy);
                        
                        return new UpdateOneModel<BlocksLanguageKey>(filter, update) { IsUpsert = true };
                    }).ToList();

                    await collection.BulkWriteAsync(bulkOps);
                }
                
                // Only the keys that were actually inserted should be in the result
                result.InsertedKeys = keysToInsert;
                result.UpsertedKeys = keysToInsert; // For timeline creation, we only care about inserted keys when shouldOverwrite is false
            }

            return result;
        }

        /// <summary>
        /// The ids among the keys' glossary tags and violations that exist in the target tenant's glossaries.
        /// </summary>
        private static async Task<HashSet<string>> ExistingGlossaryIdsAsync(IMongoDatabase database, IEnumerable<BlocksLanguageKey> keys)
        {
            var requested = keys
                .SelectMany(k => (k.GlossaryIds ?? new List<string>())
                    .Concat(k.GlossaryViolations?.Select(v => v.GlossaryId) ?? Enumerable.Empty<string>()))
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (requested.Count == 0) return new HashSet<string>(StringComparer.Ordinal);

            var existing = await database.GetCollection<BlocksGlossary>(_glossariesCollectionName)
                .Find(Builders<BlocksGlossary>.Filter.In(g => g.ItemId, requested))
                .Project(g => g.ItemId)
                .ToListAsync();
            return existing.ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>
        /// Overwrite merges the source translations into the target's by culture. A source key without
        /// translations (null) keeps the target's translations and their IsPartiallyTranslated flag, so a
        /// migration never erases translations made in the target.
        /// </summary>
        private static void KeepTargetResources(BlocksLanguageKey key, BlocksLanguageKey? existingKey)
        {
            if (existingKey == null)
            {
                return;
            }

            if (key.Resources == null)
            {
                key.Resources = existingKey.Resources;
                key.IsPartiallyTranslated = existingKey.IsPartiallyTranslated;
                return;
            }

            if (existingKey.Resources != null)
            {
                // New resources override existing ones by culture; remaining existing resources are kept
                key.Resources = MergeResources(existingKey.Resources, key.Resources);
            }
        }

        /// <summary>
        /// An overwritten target key keeps its own glossary tags and violations; a new key keeps only those of
        /// glossaries that exist in the target.
        /// </summary>
        private static void KeepTargetGlossaryData(BlocksLanguageKey key, BlocksLanguageKey? existingKey, ISet<string> targetGlossaryIds)
        {
            if (existingKey != null)
            {
                key.GlossaryIds = existingKey.GlossaryIds;
                key.GlossaryViolations = existingKey.GlossaryViolations;
                return;
            }
            key.GlossaryIds = TargetGlossaryIds(key, targetGlossaryIds);
            key.GlossaryViolations = TargetGlossaryViolations(key, targetGlossaryIds);
        }

        private static List<string>? TargetGlossaryIds(BlocksLanguageKey key, ISet<string> targetGlossaryIds) =>
            key.GlossaryIds?.Where(targetGlossaryIds.Contains).ToList();

        private static List<KeyGlossaryViolation>? TargetGlossaryViolations(BlocksLanguageKey key, ISet<string> targetGlossaryIds) =>
            key.GlossaryViolations?.Where(v => targetGlossaryIds.Contains(v.GlossaryId)).ToList();

        /// <summary>
        /// Merges existing and new resources by culture.
        /// - If a culture exists in both, the new resource replaces the existing one.
        /// - If a culture only exists in new resources, it is added.
        /// - All remaining existing resources (cultures not in new) are kept.
        /// </summary>
        private static Resource[] MergeResources(Resource[] existingResources, Resource[] newResources)
        {
            var newResourcesByCulture = newResources.ToDictionary(r => r.Culture, r => r);
            var mergedResources = new List<Resource>();

            // First, add all existing resources that are NOT in new resources (keep them as-is)
            foreach (var existingResource in existingResources)
            {
                if (!newResourcesByCulture.ContainsKey(existingResource.Culture))
                {
                    mergedResources.Add(existingResource);
                }
            }

            // Then, add all new resources (they override existing ones with same culture)
            mergedResources.AddRange(newResources);

            return mergedResources.ToArray();
        }

        public async Task<List<BlocksLanguageModule>> GetExistingModulesByNamesAsync(List<string> moduleNames, string tenantId)
        {
            if (!moduleNames.Any()) return new List<BlocksLanguageModule>();

            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageModule>(_modulesCollectionName);
            var filter = Builders<BlocksLanguageModule>.Filter.In(m => m.ModuleName, moduleNames);
            return await collection.Find(filter).ToListAsync();
        }

        public async Task<List<BlocksLanguageKey>> GetExistingKeysByModuleNameAndKeyNameAsync(
            List<(string ModuleName, string KeyName)> moduleKeyPairs,
            Dictionary<string, string> moduleNameToIdMap,
            string tenantId)
        {
            ArgumentNullException.ThrowIfNull(moduleKeyPairs);

            // One $or clause per pair: an unbounded list could exceed MongoDB's 16 MB command limit.
            if (moduleKeyPairs.Count > EnvironmentDataMigrationLimits.BatchSize)
            {
                throw new ArgumentOutOfRangeException(nameof(moduleKeyPairs), moduleKeyPairs.Count,
                    $"At most {EnvironmentDataMigrationLimits.BatchSize} pairs can be looked up at once; callers must batch.");
            }

            if (!moduleKeyPairs.Any()) return new List<BlocksLanguageKey>();

            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageKey>(_keysCollectionName);

            // Build OR filter for each ModuleId + KeyName combination
            var filters = moduleKeyPairs
                .Where(pair => moduleNameToIdMap.ContainsKey(pair.ModuleName))
                .Select(pair =>
                {
                    var moduleId = moduleNameToIdMap[pair.ModuleName];
                    return Builders<BlocksLanguageKey>.Filter.And(
                        Builders<BlocksLanguageKey>.Filter.Eq(k => k.ModuleId, moduleId),
                        Builders<BlocksLanguageKey>.Filter.Eq(k => k.KeyName, pair.KeyName)
                    );
                }).ToList();

            if (!filters.Any()) return new List<BlocksLanguageKey>();

            var combinedFilter = Builders<BlocksLanguageKey>.Filter.Or(filters);
            return await collection.Find(combinedFilter).ToListAsync();
        }

        public async Task BulkUpsertModulesByNameAsync(
            List<BlocksLanguageModule> modules,
            IReadOnlyList<BlocksLanguageModule> existingTargetModules,
            string tenantId,
            bool shouldOverwrite)
        {
            if (!modules.Any()) return;

            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageModule>(_modulesCollectionName);

            if (shouldOverwrite)
            {
                var existingIds = (existingTargetModules ?? Array.Empty<BlocksLanguageModule>())
                    .Select(m => m.ItemId)
                    .ToHashSet(StringComparer.Ordinal);

                // A module that already has a target row replaces exactly that row (by _id), so a target with
                // legacy duplicate names cannot match another row whose _id differs. A new module is matched by
                // name. Both upsert, so a row deleted since the lookup is re-created.
                var bulkOps = modules.Select(module =>
                {
                    var filter = existingIds.Contains(module.ItemId)
                        ? Builders<BlocksLanguageModule>.Filter.Eq(m => m.ItemId, module.ItemId)
                        : Builders<BlocksLanguageModule>.Filter.Eq(m => m.ModuleName, module.ModuleName);
                    return new ReplaceOneModel<BlocksLanguageModule>(filter, module) { IsUpsert = true };
                }).ToList();

                // A concurrent writer can create the same name first. The retry then replaces that row by its _id.
                await DuplicateKeyRetry.BulkWriteAsync(collection, bulkOps, retry => AdoptExistingModuleIdsAsync(collection, retry))
                    .ConfigureAwait(false);
            }
            else
            {
                // Only insert new (use $setOnInsert to avoid overwriting existing data)
                var bulkOps = modules.Select(module =>
                {
                    var filter = Builders<BlocksLanguageModule>.Filter.Eq(m => m.ModuleName, module.ModuleName);
                    var update = Builders<BlocksLanguageModule>.Update
                        .SetOnInsert(m => m.ItemId, module.ItemId)
                        .SetOnInsert(m => m.ModuleName, module.ModuleName)
                        .SetOnInsert(m => m.Name, module.Name)
                        .SetOnInsert(m => m.CreateDate, module.CreateDate)
                        .SetOnInsert(m => m.LastUpdateDate, module.LastUpdateDate)
                        .SetOnInsert(m => m.TenantId, module.TenantId)
                        .SetOnInsert(m => m.CreatedBy, module.CreatedBy)
                        .SetOnInsert(m => m.LastUpdatedBy, module.LastUpdatedBy);

                    return new UpdateOneModel<BlocksLanguageModule>(filter, update) { IsUpsert = true };
                }).ToList();

                await DuplicateKeyRetry.BulkWriteAsync(collection, bulkOps).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Points each retried module replacement at the row that now exists for its name (chosen by
        /// <see cref="DuplicateRowRule"/>), so the retry replaces that row instead of trying to change its _id.
        /// A replacement's filter cannot be changed, so the models are rebuilt.
        /// </summary>
        private static async Task<IReadOnlyList<WriteModel<BlocksLanguageModule>>> AdoptExistingModuleIdsAsync(
            IMongoCollection<BlocksLanguageModule> collection, IReadOnlyList<WriteModel<BlocksLanguageModule>> retry)
        {
            var names = retry.OfType<ReplaceOneModel<BlocksLanguageModule>>()
                .Select(r => r.Replacement.ModuleName)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (names.Count == 0)
            {
                return retry;
            }

            var existing = await collection.Find(Builders<BlocksLanguageModule>.Filter.In(m => m.ModuleName, names)).ToListAsync()
                .ConfigureAwait(false);
            var idByName = existing
                .GroupBy(m => m.ModuleName, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => DuplicateRowRule.Choose(g).ItemId, StringComparer.Ordinal);

            return retry.Select(operation =>
            {
                if (operation is ReplaceOneModel<BlocksLanguageModule> replacement
                    && idByName.TryGetValue(replacement.Replacement.ModuleName, out var itemId))
                {
                    var module = replacement.Replacement;
                    module.ItemId = itemId;
                    return (WriteModel<BlocksLanguageModule>)new ReplaceOneModel<BlocksLanguageModule>(
                        Builders<BlocksLanguageModule>.Filter.Eq(m => m.ItemId, itemId), module) { IsUpsert = true };
                }
                return operation;
            }).ToList();
        }

        /// <summary>
        /// Points each retried key replacement at the row that now exists for its ModuleId + KeyName (chosen by
        /// <see cref="DuplicateRowRule"/>), so the retry replaces that row by _id instead of trying to change its
        /// _id. A replacement's filter cannot be changed, so the models are rebuilt. It runs per batch, so it
        /// looks up at most one batch of pairs.
        /// </summary>
        private static async Task<IReadOnlyList<WriteModel<BlocksLanguageKey>>> AdoptExistingIdsAsync(
            IMongoCollection<BlocksLanguageKey> collection, IReadOnlyList<WriteModel<BlocksLanguageKey>> retry)
        {
            var replacements = retry.OfType<ReplaceOneModel<BlocksLanguageKey>>().ToList();
            if (replacements.Count == 0)
            {
                return retry;
            }

            var pairs = replacements
                .Select(r => (r.Replacement.ModuleId, r.Replacement.KeyName))
                .Distinct()
                .Select(pair => Builders<BlocksLanguageKey>.Filter.And(
                    Builders<BlocksLanguageKey>.Filter.Eq(k => k.ModuleId, pair.ModuleId),
                    Builders<BlocksLanguageKey>.Filter.Eq(k => k.KeyName, pair.KeyName)));
            var existing = await collection.Find(Builders<BlocksLanguageKey>.Filter.Or(pairs)).ToListAsync();
            var idByKey = existing
                .GroupBy(k => (k.ModuleId, k.KeyName))
                .ToDictionary(g => g.Key, g => DuplicateRowRule.Choose(g).ItemId);

            return retry.Select(operation =>
            {
                if (operation is ReplaceOneModel<BlocksLanguageKey> replacement
                    && idByKey.TryGetValue((replacement.Replacement.ModuleId, replacement.Replacement.KeyName), out var itemId))
                {
                    var key = replacement.Replacement;
                    key.ItemId = itemId;
                    return (WriteModel<BlocksLanguageKey>)new ReplaceOneModel<BlocksLanguageKey>(
                        Builders<BlocksLanguageKey>.Filter.Eq(k => k.ItemId, itemId), key) { IsUpsert = true };
                }
                return operation;
            }).ToList();
        }

        public async Task<long> CountUntrimmedKeyNamesAsync(IEnumerable<string> moduleIds, string tenantId)
        {
            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageKey>(_keysCollectionName);

            var filter = Builders<BlocksLanguageKey>.Filter.And(
                Builders<BlocksLanguageKey>.Filter.In(k => k.ModuleId, moduleIds),
                Builders<BlocksLanguageKey>.Filter.Regex(k => k.KeyName, new BsonRegularExpression(@"^\s|\s$")));

            return await collection.CountDocumentsAsync(filter);
        }

        public async Task<BulkUpsertResult> BulkUpsertKeysByModuleNameAndKeyNameAsync(
            List<BlocksLanguageKey> keys,
            List<BlocksLanguageKey> existingTargetKeys,
            Dictionary<string, string> targetModuleNameToIdMap,
            string tenantId,
            bool shouldOverwrite)
        {
            var result = new BulkUpsertResult();
            if (!keys.Any()) return result;

            var database = _dbContextProvider.GetDatabase(tenantId);
            var collection = database.GetCollection<BlocksLanguageKey>(_keysCollectionName);

            // Existing keys by ModuleId + KeyName. Legacy duplicate rows are left in place; the one that is
            // updated is chosen by DuplicateRowRule, the same rule the consumer and the retry use.
            var existingKeysDict = existingTargetKeys?
                .GroupBy(k => $"{k.ModuleId}:{k.KeyName}")
                .ToDictionary(g => g.Key, g => DuplicateRowRule.Choose(g))
                ?? new Dictionary<string, BlocksLanguageKey>();

            if (shouldOverwrite)
            {
                var targetGlossaryIds = await ExistingGlossaryIdsAsync(database, keys.Where(k => !existingKeysDict.ContainsKey($"{k.ModuleId}:{k.KeyName}")));

                // Merge resources and replace existing + insert new
                var keysToUpsert = keys.Select(key =>
                {
                    var lookupKey = $"{key.ModuleId}:{key.KeyName}";
                    existingKeysDict.TryGetValue(lookupKey, out var existingKey);
                    KeepTargetResources(key, existingKey);
                    KeepTargetGlossaryData(key, existingKey, targetGlossaryIds);
                    return (Key: key, Existing: existingKey);
                }).ToList();

                var bulkOps = keysToUpsert.Select(entry =>
                {
                    var (key, existingKey) = entry;
                    FilterDefinition<BlocksLanguageKey> filter;
                    if (existingKey != null)
                    {
                        // Replace exactly the row the lookup found, so a legacy duplicate with another _id is
                        // never matched. Upsert re-creates the row if it was deleted since the lookup.
                        key.ItemId = existingKey.ItemId;
                        filter = Builders<BlocksLanguageKey>.Filter.Eq(k => k.ItemId, existingKey.ItemId);
                    }
                    else
                    {
                        filter = Builders<BlocksLanguageKey>.Filter.And(
                            Builders<BlocksLanguageKey>.Filter.Eq(k => k.ModuleId, key.ModuleId),
                            Builders<BlocksLanguageKey>.Filter.Eq(k => k.KeyName, key.KeyName));
                    }
                    return new ReplaceOneModel<BlocksLanguageKey>(filter, key) { IsUpsert = true };
                }).ToList();

                // With the unique key index, a concurrent writer can win the insert. The retry then
                // replaces that writer's row, keeping its _id (a replacement may not change _id).
                await DuplicateKeyRetry.BulkWriteAsync(collection, bulkOps, retry => AdoptExistingIdsAsync(collection, retry));

                // When shouldOverwrite is true, all keys are considered "upserted" for timeline purposes
                result.UpsertedKeys = keysToUpsert.Select(entry => entry.Key).ToList();
                result.InsertedKeys = keysToUpsert.Where(entry => entry.Existing == null).Select(entry => entry.Key).ToList();
                result.UpdatedKeys = keysToUpsert.Where(entry => entry.Existing != null).Select(entry => entry.Key).ToList();
            }
            else
            {
                // Get existing keys first to determine what will actually be inserted
                var keysToInsert = keys.Where(k => !existingKeysDict.ContainsKey($"{k.ModuleId}:{k.KeyName}")).ToList();

                if (keysToInsert.Any())
                {
                    var targetGlossaryIds = await ExistingGlossaryIdsAsync(database, keysToInsert);
                    // Only insert new (use $setOnInsert to avoid overwriting existing data)
                    var bulkOps = keysToInsert.Select(key =>
                    {
                        var filter = Builders<BlocksLanguageKey>.Filter.And(
                            Builders<BlocksLanguageKey>.Filter.Eq(k => k.ModuleId, key.ModuleId),
                            Builders<BlocksLanguageKey>.Filter.Eq(k => k.KeyName, key.KeyName)
                        );
                        var update = Builders<BlocksLanguageKey>.Update
                            .SetOnInsert(k => k.ItemId, key.ItemId)
                            .SetOnInsert(k => k.KeyName, key.KeyName)
                            .SetOnInsert(k => k.ModuleId, key.ModuleId)
                            .SetOnInsert(k => k.Value, key.Value)
                            .SetOnInsert(k => k.Resources, key.Resources)
                            .SetOnInsert(k => k.Routes, key.Routes)
                            .SetOnInsert(k => k.IsPartiallyTranslated, key.IsPartiallyTranslated)
                            .SetOnInsert(k => k.GlossaryIds, TargetGlossaryIds(key, targetGlossaryIds))
                            .SetOnInsert(k => k.GlossaryViolations, TargetGlossaryViolations(key, targetGlossaryIds))
                            .SetOnInsert(k => k.CreateDate, key.CreateDate)
                            .SetOnInsert(k => k.LastUpdateDate, key.LastUpdateDate)
                            .SetOnInsert(k => k.TenantId, key.TenantId)
                            .SetOnInsert(k => k.CreatedBy, key.CreatedBy)
                            .SetOnInsert(k => k.LastUpdatedBy, key.LastUpdatedBy);

                        return new UpdateOneModel<BlocksLanguageKey>(filter, update) { IsUpsert = true };
                    }).ToList();

                    await DuplicateKeyRetry.BulkWriteAsync(collection, bulkOps);
                }

                // Only the keys that were actually inserted should be in the result
                result.InsertedKeys = keysToInsert;
                result.UpsertedKeys = keysToInsert;
            }

            return result;
        }
    }
}
