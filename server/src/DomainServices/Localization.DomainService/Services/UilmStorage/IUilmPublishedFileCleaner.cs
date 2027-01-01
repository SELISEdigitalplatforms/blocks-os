namespace Localization.DomainService.Services.UilmStorage
{
    /// <summary>
    /// Removes the published files (<c>UilmFiles</c> pointers) of modules and languages that no longer exist, and
    /// retires their Storage files with <see cref="UilmStorageOptions.RetireDelay"/>; maintenance deletes them later.
    /// Works in the current tenant. Database errors are thrown: callers treat the cleanup as best effort.
    /// </summary>
    public interface IUilmPublishedFileCleaner
    {
        /// <summary>
        /// Removes every row of <paramref name="moduleName"/> published before <paramref name="publishedBefore"/> (or never
        /// stamped: legacy rows). Nothing is removed for a blank name.
        /// </summary>
        Task<UilmCleanupResult> RemoveModuleAsync(string moduleName, DateTime publishedBefore);

        /// <summary>
        /// Removes the rows of <paramref name="languageCode"/> in every module, published before
        /// <paramref name="publishedBefore"/>. Nothing is removed for a blank code or the <c>key</c> file.
        /// </summary>
        Task<UilmCleanupResult> RemoveLanguageAsync(string languageCode, DateTime publishedBefore);

        /// <summary>
        /// Removes the rows whose module name is not the name of a module the tenant has now, whose version is below
        /// <paramref name="olderThanVersion"/> and that were published before this call started. At most
        /// <see cref="UilmPublishedFileCleaner.PruneCap"/> rows per call; <see cref="UilmCleanupResult.Remaining"/> counts
        /// the rest. Nothing is removed when the module list reads empty.
        /// </summary>
        Task<UilmCleanupResult> RemoveDeletedModulesAsync(int olderThanVersion);
    }

    /// <summary>What a cleanup removed: pointer rows, distinct ledger files retired, and rows left for a later run.</summary>
    public readonly record struct UilmCleanupResult(int RemovedPointers, int RetiredFiles, int Remaining);
}
