using Localization.DomainService.Services;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Entities;
using MongoDB.Driver;

namespace Localization.DomainService.Repositories
{
    public interface IEnvironmentDataMigrationRepository
    {
        Task<List<BlocksLanguageModule>> GetAllModulesAsync(string tenantId);
        Task<List<BlocksLanguageKey>> GetAllKeysAsync(string tenantId);

        /// <summary>
        /// The id, module, name and last update of every key, ordered by id, without the key contents.
        /// The migration picks its keys from these and then fetches them in batches.
        /// </summary>
        Task<List<SourceKeyRef>> GetKeyRefsAsync(string tenantId);
        Task<List<BlocksLanguageKey>> GetExistingKeysByItemIdsAsync(List<string> itemIds, string tenantId);
        /// <summary>
        /// The target keys for the given pairs. At most <see cref="EnvironmentDataMigrationLimits.BatchSize"/>
        /// pairs; more throw <see cref="ArgumentOutOfRangeException"/> before MongoDB is queried.
        /// </summary>
        Task<List<BlocksLanguageKey>> GetExistingKeysByModuleNameAndKeyNameAsync(List<(string ModuleName, string KeyName)> moduleKeyPairs, Dictionary<string, string> moduleNameToIdMap, string tenantId);
        Task<List<BlocksLanguageModule>> GetExistingModulesByNamesAsync(List<string> moduleNames, string tenantId);
        Task BulkUpsertModulesAsync(List<BlocksLanguageModule> modules, string tenantId, bool shouldOverwrite);
        /// <summary>
        /// Upserts modules by name. With overwrite, a module whose ItemId is one of
        /// <paramref name="existingTargetModules"/> replaces that row by _id; other modules are matched by name.
        /// </summary>
        Task BulkUpsertModulesByNameAsync(List<BlocksLanguageModule> modules, IReadOnlyList<BlocksLanguageModule> existingTargetModules, string tenantId, bool shouldOverwrite);
        Task<BulkUpsertResult> BulkUpsertKeysAsync(List<BlocksLanguageKey> keys, List<BlocksLanguageKey> existingTargetKeys, string tenantId, bool shouldOverwrite);
        Task<BulkUpsertResult> BulkUpsertKeysByModuleNameAndKeyNameAsync(List<BlocksLanguageKey> keys, List<BlocksLanguageKey> existingTargetKeys, Dictionary<string, string> targetModuleNameToIdMap, string tenantId, bool shouldOverwrite);
        Task UpdateMigrationTrackerAsync(string trackerId, ServiceMigrationStatus LanguageServiceStatus);

        /// <summary>Counts keys in the given modules whose name has leading or trailing whitespace.</summary>
        Task<long> CountUntrimmedKeyNamesAsync(IEnumerable<string> moduleIds, string tenantId);
    }

    /// <summary>A source key without its contents: enough to choose and order the keys a migration copies.</summary>
    public record SourceKeyRef(string ItemId, string ModuleId, string? KeyName, DateTime LastUpdateDate);

    public static class EnvironmentDataMigrationLimits
    {
        /// <summary>Keys per migration batch, and the most pairs one target lookup may contain.</summary>
        public const int BatchSize = 1000;
    }

    /// <summary>
    /// Chooses which of several target rows with the same identity (module name, or module and key name) a
    /// migration updates: the earliest CreateDate, ties broken by the smallest ItemId (ordinal). The other rows
    /// are left unchanged.
    /// </summary>
    public static class DuplicateRowRule
    {
        public static T Choose<T>(IEnumerable<T> rows) where T : BaseEntity =>
            rows.OrderBy(r => r.CreateDate).ThenBy(r => r.ItemId, StringComparer.Ordinal).First();
    }

    public class BulkUpsertResult
    {
        public List<BlocksLanguageKey> UpsertedKeys { get; set; } = new List<BlocksLanguageKey>();
        public List<BlocksLanguageKey> InsertedKeys { get; set; } = new List<BlocksLanguageKey>();
        public List<BlocksLanguageKey> UpdatedKeys { get; set; } = new List<BlocksLanguageKey>();
    }
}
