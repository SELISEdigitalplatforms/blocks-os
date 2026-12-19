using Localization.DomainService.Repositories;
using Microsoft.Extensions.Logging;

namespace Localization.DomainService.Services
{
    /// <summary>What a copy did (or a review would do) to one kind of row in the target.</summary>
    public sealed class EnvironmentDataCopyCounts
    {
        /// <summary>Rows not in the target yet.</summary>
        public int New { get; set; }

        /// <summary>Rows in the target written again (overwrite on).</summary>
        public int Updated { get; set; }

        /// <summary>Rows in the target left as they are (overwrite off).</summary>
        public int Unchanged { get; set; }

        /// <summary>Source keys not copied: no name after trimming, no source module, or deleted from the source meanwhile.</summary>
        public int Skipped { get; set; }
    }

    /// <summary>The counts of a copy or review: modules and keys.</summary>
    public sealed record EnvironmentDataCopyResult(EnvironmentDataCopyCounts Modules, EnvironmentDataCopyCounts Keys);

    /// <summary>
    /// The module and key copy of an environment data migration: modules by name, then keys by module name and key name,
    /// existing rows overwritten only with <c>shouldOverwrite</c>; nothing is deleted. Used by the
    /// <c>EnvironmentDataMigrationEvent</c> consumer and the environment migration step, each with its own logger.
    /// </summary>
    public sealed partial class EnvironmentDataCopier
    {
        private readonly IKeyManagementService _keyManagementService;
        private readonly IEnvironmentDataMigrationRepository _migrationRepository;
        private readonly ILocalizationUniquenessRepository _uniquenessRepository;
        private readonly ILogger _logger;

        public EnvironmentDataCopier(
            IKeyManagementService keyManagementService,
            IEnvironmentDataMigrationRepository migrationRepository,
            ILocalizationUniquenessRepository uniquenessRepository,
            ILogger logger)
        {
            _keyManagementService = keyManagementService;
            _migrationRepository = migrationRepository;
            _uniquenessRepository = uniquenessRepository;
            _logger = logger;
        }

        /// <summary>Copies the modules and keys of <paramref name="sourceTenantId"/> into <paramref name="targetTenantId"/>.</summary>
        public async Task<EnvironmentDataCopyResult> CopyAsync(string sourceTenantId, string targetTenantId, bool shouldOverwrite)
        {
            // A clean target gets its unique indexes before anything is written, so this
            // migration cannot add a second row for an existing key.
            await EnsureUniqueIndexesAsync(targetTenantId).ConfigureAwait(false);

            // Migrate BlocksLanguageModule first (as Keys depend on Modules)
            var modules = await MigrateModulesAsync(sourceTenantId, targetTenantId, shouldOverwrite).ConfigureAwait(false);

            // Then migrate BlocksLanguageKey
            var keys = await MigrateKeysAsync(sourceTenantId, targetTenantId, shouldOverwrite).ConfigureAwait(false);
            return new EnvironmentDataCopyResult(modules, keys);
        }

        /// <summary>
        /// What <see cref="CopyAsync"/> would do, counted with the same matching (module name; module name and trimmed key
        /// name; one source row per identity); nothing is written. Skipped counts only keys without a name or source module.
        /// </summary>
        public async Task<EnvironmentDataCopyResult> ReviewAsync(string sourceTenantId, string targetTenantId, bool shouldOverwrite)
        {
            var sourceModules = await _migrationRepository.GetAllModulesAsync(sourceTenantId).ConfigureAwait(false);
            var moduleNames = sourceModules.Select(m => m.ModuleName).Distinct(StringComparer.Ordinal).ToList();
            var modules = new EnvironmentDataCopyCounts();
            if (moduleNames.Count > 0)
            {
                var existing = (await _migrationRepository.GetExistingModulesByNamesAsync(moduleNames, targetTenantId).ConfigureAwait(false))
                    .Select(m => m.ModuleName)
                    .ToHashSet(StringComparer.Ordinal);
                Count(modules, moduleNames.Count(existing.Contains), moduleNames.Count, shouldOverwrite);
            }

            var keys = new EnvironmentDataCopyCounts();
            var keyRefs = await _migrationRepository.GetKeyRefsAsync(sourceTenantId).ConfigureAwait(false);
            if (keyRefs.Count == 0)
            {
                return new EnvironmentDataCopyResult(modules, keys);
            }

            var sourceModuleIdToNameMap = sourceModules
                .GroupBy(m => m.ItemId)
                .ToDictionary(g => g.Key, g => g.First().ModuleName);
            var targetModuleNameToIdMap = (await _migrationRepository.GetAllModulesAsync(targetTenantId).ConfigureAwait(false))
                .GroupBy(m => m.ModuleName)
                .ToDictionary(g => g.Key, g => DuplicateRowRule.Choose(g).ItemId);

            // The modules are copied first, so every key of a source module has a target module by then.
            var mapped = keyRefs
                .Select(r => (ModuleName: r.ModuleId != null ? sourceModuleIdToNameMap.GetValueOrDefault(r.ModuleId) : null, KeyName: r.KeyName?.Trim()))
                .Where(p => p.ModuleName != null && !string.IsNullOrEmpty(p.KeyName))
                .Select(p => (ModuleName: p.ModuleName!, KeyName: p.KeyName!))
                .ToList();
            keys.Skipped = keyRefs.Count - mapped.Count;
            var pairs = mapped.Distinct().ToList();

            var existingKeys = 0;
            foreach (var batch in pairs.Where(p => targetModuleNameToIdMap.ContainsKey(p.ModuleName)).Chunk(EnvironmentDataMigrationLimits.BatchSize))
            {
                var found = (await _migrationRepository.GetExistingKeysByModuleNameAndKeyNameAsync(batch.ToList(), targetModuleNameToIdMap, targetTenantId).ConfigureAwait(false))
                    .Select(k => $"{k.ModuleId}:{k.KeyName}")
                    .ToHashSet(StringComparer.Ordinal);
                existingKeys += batch.Count(p => found.Contains($"{targetModuleNameToIdMap[p.ModuleName]}:{p.KeyName}"));
            }

            Count(keys, existingKeys, pairs.Count, shouldOverwrite);
            return new EnvironmentDataCopyResult(modules, keys);
        }

        private static void Count(EnvironmentDataCopyCounts counts, int existing, int total, bool shouldOverwrite)
        {
            counts.New = total - existing;
            if (shouldOverwrite)
            {
                counts.Updated = existing;
            }
            else
            {
                counts.Unchanged = existing;
            }
        }

        private async Task EnsureUniqueIndexesAsync(string tenantId)
        {
            try
            {
                await _uniquenessRepository.EnsureUniqueIndexesAsync(tenantId).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Enforcement is a safeguard; the migration continues as it did before it existed.
                _logger.LogError(ex, "Could not ensure unique indexes for target project {TargetedProjectKey}; continuing the migration", tenantId);
            }
        }

        private async Task<EnvironmentDataCopyCounts> MigrateModulesAsync(string projectKey, string targetedProjectKey, bool shouldOverwrite)
        {
            var counts = new EnvironmentDataCopyCounts();
            _logger.LogInformation("Starting BlocksLanguageModule migration from {ProjectKey} to {TargetedProjectKey}",
                projectKey, targetedProjectKey);

            // Get source modules from source project database
            var sourceModules = await _migrationRepository.GetAllModulesAsync(projectKey).ConfigureAwait(false);

            if (!sourceModules.Any())
            {
                _logger.LogInformation("No modules found in source project {ProjectKey}", projectKey);
                return counts;
            }

            // One target module per name: source modules sharing a name would otherwise each get their own
            // new id and collide on the same target row. The latest updated one wins (ties: smallest ItemId).
            var uniqueSourceModules = sourceModules
                .GroupBy(m => m.ModuleName, StringComparer.Ordinal)
                .Select(g => g
                    .OrderByDescending(m => m.LastUpdateDate)
                    .ThenBy(m => m.ItemId, StringComparer.Ordinal)
                    .First())
                .ToList();

            var deduplicatedModules = sourceModules.Count - uniqueSourceModules.Count;
            if (deduplicatedModules > 0)
            {
                LogSourceModulesDeduplicated(_logger, deduplicatedModules);
            }

            // Get existing modules from target to preserve their ItemIds
            var sourceModuleNames = uniqueSourceModules.Select(m => m.ModuleName).ToList();
            var existingTargetModules = await _migrationRepository.GetExistingModulesByNamesAsync(sourceModuleNames, targetedProjectKey).ConfigureAwait(false);

            // Legacy duplicate rows are left in place; the same rule as the repository picks the one to update.
            var existingGroups = existingTargetModules
                .GroupBy(m => m.ModuleName, StringComparer.Ordinal)
                .ToList();
            var duplicateGroups = existingGroups.Count(g => g.Count() > 1);
            if (duplicateGroups > 0)
            {
                LogDuplicateTargetModules(_logger, targetedProjectKey, duplicateGroups);
            }

            var existingModuleByName = existingGroups
                .ToDictionary(g => g.Key, g => DuplicateRowRule.Choose(g), StringComparer.Ordinal);

            // Prepare modules for target environment - preserve existing ItemId or generate new one
            var targetModules = uniqueSourceModules.Select(sourceModule =>
            {
                // Use existing ItemId if module exists in target, otherwise generate new one
                var itemId = existingModuleByName.TryGetValue(sourceModule.ModuleName, out var existingModule)
                    ? existingModule.ItemId
                    : Guid.NewGuid().ToString();

                return new BlocksLanguageModule
                {
                    ItemId = itemId,
                    ModuleName = sourceModule.ModuleName,
                    Name = sourceModule.Name,
                    CreateDate = existingModule?.CreateDate ?? sourceModule.CreateDate, // Preserve target's create date if exists
                    LastUpdateDate = DateTime.UtcNow,
                    TenantId = targetedProjectKey,
                    CreatedBy = existingModule?.CreatedBy ?? sourceModule.CreatedBy,
                    LastUpdatedBy = sourceModule.LastUpdatedBy
                };
            }).ToList();

            // Bulk upsert modules: known rows by _id, new ones by ModuleName
            await _migrationRepository.BulkUpsertModulesByNameAsync(targetModules, existingTargetModules, targetedProjectKey, shouldOverwrite).ConfigureAwait(false);

            var operationType = shouldOverwrite ? "upserted" : "inserted new";
            _logger.LogInformation("BlocksLanguageModule migration completed from {ProjectKey} to {TargetedProjectKey}: bulk {OperationType} {Count} modules",
                projectKey, targetedProjectKey, operationType, targetModules.Count);

            Count(counts, targetModules.Count(m => existingModuleByName.ContainsKey(m.ModuleName)), targetModules.Count, shouldOverwrite);
            return counts;
        }

        /// <summary>A source key chosen for migration: its id, trimmed name and source module name.</summary>
        private sealed record KeyToMigrate(string ItemId, string KeyName, string ModuleName);

        private async Task<EnvironmentDataCopyCounts> MigrateKeysAsync(string projectKey, string targetedProjectKey, bool shouldOverwrite)
        {
            var counts = new EnvironmentDataCopyCounts();
            _logger.LogInformation("Starting BlocksLanguageKey migration from {ProjectKey} to {TargetedProjectKey}",
                projectKey, targetedProjectKey);

            // Only the key references are read up front; the full keys are fetched one batch at a time,
            // so the size of the source project does not decide whether the migration can run.
            var keyRefs = await _migrationRepository.GetKeyRefsAsync(projectKey).ConfigureAwait(false);

            if (!keyRefs.Any())
            {
                _logger.LogInformation("No keys found in source project {ProjectKey}", projectKey);
                return counts;
            }

            // Key names are matched and written trimmed, as the XLIFF import already does, so
            // " save " in the source updates "save" in the target instead of adding a near-duplicate.
            var trimmedRefs = TrimKeyNames(keyRefs);

            // Get all modules from both source and target environments for ModuleName to ModuleId mapping.
            // All source modules are mapped (not only the de-duplicated ones), so keys under every source
            // module sharing a name land in the one target module of that name.
            var sourceModules = await _migrationRepository.GetAllModulesAsync(projectKey).ConfigureAwait(false);
            var targetModules = await _migrationRepository.GetAllModulesAsync(targetedProjectKey).ConfigureAwait(false);

            var sourceModuleIdToNameMap = sourceModules
                .GroupBy(m => m.ItemId)
                .ToDictionary(g => g.Key, g => g.First().ModuleName);
            // Legacy duplicate target modules: keys go to the row the module migration updated
            var targetModuleNameToIdMap = targetModules
                .GroupBy(m => m.ModuleName)
                .ToDictionary(g => g.Key, g => DuplicateRowRule.Choose(g).ItemId);

            var mappedRefs = trimmedRefs
                .Where(r => r.Ref.ModuleId != null
                         && sourceModuleIdToNameMap.TryGetValue(r.Ref.ModuleId, out var moduleName)
                         && moduleName != null
                         && targetModuleNameToIdMap.ContainsKey(moduleName))
                .Select(r => (r.Ref, r.KeyName, ModuleName: sourceModuleIdToNameMap[r.Ref.ModuleId]))
                .ToList();

            // Reported after the batches, together with the keys deleted from the source in the meantime (C2, C3).
            var unmappedKeysCount = trimmedRefs.Count - mappedRefs.Count;

            // One key per (ModuleName, KeyName): the latest updated wins, ties by the smallest ItemId.
            // The winners are copied in ItemId order, in batches.
            var keysToMigrate = mappedRefs
                .GroupBy(r => (r.ModuleName, r.KeyName))
                .Select(g => g
                    .OrderByDescending(r => r.Ref.LastUpdateDate)
                    .ThenBy(r => r.Ref.ItemId, StringComparer.Ordinal)
                    .First())
                .OrderBy(r => r.Ref.ItemId, StringComparer.Ordinal)
                .Select(r => new KeyToMigrate(r.Ref.ItemId, r.KeyName, r.ModuleName))
                .ToList();

            var deduplicatedCount = mappedRefs.Count - keysToMigrate.Count;
            if (deduplicatedCount > 0)
            {
                _logger.LogInformation("Deduplicated {DeduplicatedCount} keys with same ModuleName+KeyName combination", deduplicatedCount);
            }

            await LogUntrimmedTargetKeyNamesAsync(
                keysToMigrate.Select(k => targetModuleNameToIdMap[k.ModuleName]).Distinct().ToList(),
                targetedProjectKey).ConfigureAwait(false);

            // One operation id for the whole run, so all batches show as one operation in the key timeline.
            var operationId = Guid.NewGuid().ToString();
            var batches = keysToMigrate.Chunk(EnvironmentDataMigrationLimits.BatchSize).ToList();
            var affectedKeysCount = 0;
            var deletedKeysCount = 0;

            for (var index = 0; index < batches.Count; index++)
            {
                var (affected, deleted, migrated) = await MigrateKeyBatchAsync(
                    projectKey, targetedProjectKey, shouldOverwrite, batches[index], targetModuleNameToIdMap, operationId, counts).ConfigureAwait(false);
                affectedKeysCount += affected;
                deletedKeysCount += deleted;

                LogKeyBatchMigrated(_logger, index + 1, batches.Count, migrated);
            }

            // One skipped total per run: keys without a target module, plus keys deleted from the source
            // between reading the references and fetching their batch.
            var skippedKeysCount = unmappedKeysCount + deletedKeysCount;
            if (skippedKeysCount > 0)
            {
                LogKeysSkipped(_logger, skippedKeysCount, unmappedKeysCount, deletedKeysCount, projectKey);
            }

            var operationType = shouldOverwrite ? "upserted" : "inserted new";
            _logger.LogInformation("BlocksLanguageKey migration completed from {ProjectKey} to {TargetedProjectKey}: bulk {OperationType} {Count} keys",
                projectKey, targetedProjectKey, operationType, affectedKeysCount);

            counts.Skipped = (keyRefs.Count - trimmedRefs.Count) + skippedKeysCount;
            return counts;
        }

        /// <summary>
        /// Copies one batch: fetches its source keys, looks up their target rows, upserts them and writes their
        /// timelines. Returns the keys written (overwrite) or inserted, the keys deleted from the source since
        /// they were chosen, and the keys sent to the target; adds the batch to <paramref name="counts"/>.
        /// </summary>
        private async Task<(int Affected, int Deleted, int Migrated)> MigrateKeyBatchAsync(
            string projectKey,
            string targetedProjectKey,
            bool shouldOverwrite,
            KeyToMigrate[] batch,
            Dictionary<string, string> targetModuleNameToIdMap,
            string operationId,
            EnvironmentDataCopyCounts counts)
        {
            var sourceKeys = await _migrationRepository.GetExistingKeysByItemIdsAsync(
                batch.Select(k => k.ItemId).ToList(), projectKey).ConfigureAwait(false);
            var sourceKeyById = sourceKeys
                .GroupBy(k => k.ItemId)
                .ToDictionary(g => g.Key, g => g.First());

            // A key deleted from the source since its reference was read is skipped. The others keep the
            // (trimmed) identity they were chosen by, so a batch never holds two keys for the same target row.
            var present = batch
                .Where(k => sourceKeyById.ContainsKey(k.ItemId))
                .Select(k => (Key: k, Source: sourceKeyById[k.ItemId]))
                .ToList();
            var deleted = batch.Length - present.Count;

            if (present.Count == 0)
            {
                return (0, deleted, 0);
            }

            var moduleKeyPairs = present.Select(p => (p.Key.ModuleName, p.Key.KeyName)).ToList();
            var existingTargetKeys = await _migrationRepository.GetExistingKeysByModuleNameAndKeyNameAsync(
                moduleKeyPairs, targetModuleNameToIdMap, targetedProjectKey).ConfigureAwait(false);

            // Legacy duplicate target keys: the same rule as the repository picks the row that is updated
            var existingKeysByModuleIdAndKeyName = existingTargetKeys
                .GroupBy(k => $"{k.ModuleId}:{k.KeyName}")
                .ToDictionary(g => g.Key, g => DuplicateRowRule.Choose(g));

            var targetKeys = present.Select(p =>
            {
                var sourceKey = p.Source;
                var targetModuleId = targetModuleNameToIdMap[p.Key.ModuleName];
                existingKeysByModuleIdAndKeyName.TryGetValue($"{targetModuleId}:{p.Key.KeyName}", out var existingKey);

                return new BlocksLanguageKey
                {
                    ItemId = existingKey?.ItemId ?? Guid.NewGuid().ToString(), // Preserve existing ItemId or generate new
                    KeyName = p.Key.KeyName,
                    ModuleId = targetModuleId, // Map to target environment's ModuleId
                    Value = sourceKey.Value,
                    Resources = sourceKey.Resources,
                    Routes = sourceKey.Routes,
                    IsPartiallyTranslated = sourceKey.IsPartiallyTranslated,
                    CreateDate = existingKey?.CreateDate ?? sourceKey.CreateDate, // Preserve target's create date if exists
                    LastUpdateDate = DateTime.UtcNow,
                    TenantId = targetedProjectKey,
                    CreatedBy = existingKey?.CreatedBy ?? sourceKey.CreatedBy,
                    LastUpdatedBy = sourceKey.LastUpdatedBy
                };
            }).ToList();

            var upsertResult = await _migrationRepository.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                targetKeys, existingTargetKeys, targetModuleNameToIdMap, targetedProjectKey, shouldOverwrite).ConfigureAwait(false);

            counts.New += upsertResult.InsertedKeys.Count;
            if (shouldOverwrite)
            {
                counts.Updated += targetKeys.Count - upsertResult.InsertedKeys.Count;

                // When overwriting, create timeline entries for all keys with their previous data
                await _keyManagementService.CreateBulkKeyTimelineEntriesAsync(
                    targetKeys, existingTargetKeys, LogFromConstants.EnvironmentDataMigration, targetedProjectKey, operationId).ConfigureAwait(false);
                return (targetKeys.Count, deleted, targetKeys.Count);
            }

            counts.Unchanged += targetKeys.Count - upsertResult.InsertedKeys.Count;

            // When not overwriting, only create timeline entries for keys that were actually inserted (new keys)
            if (upsertResult.InsertedKeys.Any())
            {
                await _keyManagementService.CreateBulkKeyTimelineEntriesAsync(
                    upsertResult.InsertedKeys, LogFromConstants.EnvironmentDataMigration, targetedProjectKey, operationId).ConfigureAwait(false);
            }
            return (upsertResult.InsertedKeys.Count, deleted, targetKeys.Count);
        }

        private List<(SourceKeyRef Ref, string KeyName)> TrimKeyNames(List<SourceKeyRef> keyRefs)
        {
            var kept = new List<(SourceKeyRef Ref, string KeyName)>(keyRefs.Count);
            foreach (var keyRef in keyRefs)
            {
                var trimmedName = keyRef.KeyName?.Trim();
                if (string.IsNullOrEmpty(trimmedName))
                {
                    continue;
                }

                kept.Add((keyRef, trimmedName));
            }

            var skipped = keyRefs.Count - kept.Count;
            if (skipped > 0)
            {
                _logger.LogWarning("Skipped {SkippedCount} source keys whose name is empty after trimming", skipped);
            }

            return kept;
        }

        /// <summary>
        /// Rows written by earlier migrations may still carry untrimmed names. They are left as they
        /// are; the count only tells operators they exist.
        /// </summary>
        private async Task LogUntrimmedTargetKeyNamesAsync(List<string> moduleIds, string targetedProjectKey)
        {
            if (moduleIds.Count == 0)
            {
                return;
            }

            try
            {
                var untrimmed = await _migrationRepository.CountUntrimmedKeyNamesAsync(moduleIds, targetedProjectKey).ConfigureAwait(false);
                if (untrimmed > 0)
                {
                    _logger.LogInformation("Target project {TargetedProjectKey} has {UntrimmedCount} key names with leading or trailing whitespace in the migrated modules; they are left unchanged",
                        targetedProjectKey, untrimmed);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not count untrimmed key names in target project {TargetedProjectKey}", targetedProjectKey);
            }
        }

        [LoggerMessage(Level = LogLevel.Information, Message = "Deduplicated {Count} source modules with the same ModuleName")]
        private static partial void LogSourceModulesDeduplicated(ILogger logger, int count);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Target project {TargetedProjectKey} has {GroupCount} module names with duplicate rows; the oldest row of each is updated")]
        private static partial void LogDuplicateTargetModules(ILogger logger, string targetedProjectKey, int groupCount);

        [LoggerMessage(Level = LogLevel.Debug, Message = "Migrated key batch {BatchNumber}/{BatchCount} ({Count} keys)")]
        private static partial void LogKeyBatchMigrated(ILogger logger, int batchNumber, int batchCount, int count);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped {SkippedCount} keys: {UnmappedCount} due to missing module mapping in target environment, {DeletedCount} deleted from source project {ProjectKey} during the migration")]
        private static partial void LogKeysSkipped(ILogger logger, int skippedCount, int unmappedCount, int deletedCount, string projectKey);
    }
}
