using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.UilmStorage;
using Localization.DomainService.Shared.Utilities;
using Microsoft.Extensions.Logging;

namespace Localization.DomainService.Services.UilmStorage
{
    /// <summary>
    /// Cleans up the published files of deleted modules and languages. Rows are read and deleted in one pass per
    /// page (<see cref="IKeyRepository.DeleteUilmFilesOfModuleAsync"/> and its siblings), and their files are retired
    /// in one ledger write, with the same grace period as replaced files. It never calls Storage.
    /// </summary>
    public sealed partial class UilmPublishedFileCleaner : IUilmPublishedFileCleaner
    {
        /// <summary>Rows removed per page by the full-publish prune, as maintenance's reconcile page.</summary>
        public const int PrunePageSize = 500;

        /// <summary>The most rows one full publish prunes; the next full publish prunes the rest.</summary>
        public const int PruneCap = 10_000;

        public const string ModuleDeletedReason = "module-deleted";
        public const string LanguageDeletedReason = "language-deleted";
        public const string ModulePrunedReason = "module-pruned";

        private readonly IKeyRepository _keyRepository;
        private readonly IModuleRepository _moduleRepository;
        private readonly IUilmStoredFileRepository _storedFiles;
        private readonly UilmStorageInfrastructure _infrastructure;
        private readonly ILogger<UilmPublishedFileCleaner> _logger;

        public UilmPublishedFileCleaner(
            IKeyRepository keyRepository,
            IModuleRepository moduleRepository,
            IUilmStoredFileRepository storedFiles,
            UilmStorageInfrastructure infrastructure,
            ILogger<UilmPublishedFileCleaner> logger)
        {
            _keyRepository = keyRepository;
            _moduleRepository = moduleRepository;
            _storedFiles = storedFiles;
            _infrastructure = infrastructure;
            _logger = logger;
        }

        public async Task<UilmCleanupResult> RemoveModuleAsync(string moduleName, DateTime publishedBefore)
        {
            if (string.IsNullOrWhiteSpace(moduleName))
            {
                LogBlankModuleName(_logger);
                return default;
            }

            var removed = await _keyRepository.DeleteUilmFilesOfModuleAsync(moduleName, publishedBefore).ConfigureAwait(false);
            var retired = await RetireAsync(removed).ConfigureAwait(false);
            if (removed.Count > 0)
            {
                var subject = LogSafe.Value(moduleName);
                LogCleaned(_logger, ModuleDeletedReason, subject, removed.Count, retired);
            }
            return new UilmCleanupResult(removed.Count, retired, 0);
        }

        public async Task<UilmCleanupResult> RemoveLanguageAsync(string languageCode, DateTime publishedBefore)
        {
            if (string.IsNullOrWhiteSpace(languageCode) || string.Equals(languageCode, UilmFile.KeyLanguage, StringComparison.Ordinal))
                return default;

            var removed = await _keyRepository.DeleteUilmFilesOfLanguageAsync(languageCode, publishedBefore).ConfigureAwait(false);
            var retired = await RetireAsync(removed).ConfigureAwait(false);
            if (removed.Count > 0)
            {
                var subject = LogSafe.Value(languageCode);
                LogCleaned(_logger, LanguageDeletedReason, subject, removed.Count, retired);
            }
            return new UilmCleanupResult(removed.Count, retired, 0);
        }

        public async Task<UilmCleanupResult> RemoveDeletedModulesAsync(int olderThanVersion)
        {
            // T: rows published from now on (a concurrent publish of a re-created name) are never pruned.
            var startedAt = _infrastructure.UtcNow();
            var names = (await _moduleRepository.GetAllAsync().ConfigureAwait(false))
                .Select(m => m.ModuleName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (names.Count == 0)
            {
                // An empty list is no evidence that every module was deleted (a read against the wrong tenant, say).
                LogPruneSkipped(_logger);
                return default;
            }

            var removedPointers = 0;
            var retiredFiles = 0;
            while (removedPointers < PruneCap)
            {
                var page = await _keyRepository
                    .DeleteUilmFilesOfOtherModulesAsync(names, olderThanVersion, startedAt, Math.Min(PrunePageSize, PruneCap - removedPointers))
                    .ConfigureAwait(false);
                removedPointers += page.Count;
                retiredFiles += await RetireAsync(page).ConfigureAwait(false);
                if (page.Count < PrunePageSize) break;
            }

            var remaining = removedPointers >= PruneCap
                ? (int)Math.Min(int.MaxValue, await _keyRepository.CountUilmFilesOfOtherModulesAsync(names, olderThanVersion, startedAt).ConfigureAwait(false))
                : 0;
            if (removedPointers > 0) LogCleaned(_logger, ModulePrunedReason, "module names that no longer exist", removedPointers, retiredFiles);
            if (remaining > 0) LogPruneRemaining(_logger, remaining);
            return new UilmCleanupResult(removedPointers, retiredFiles, remaining);
        }

        /// <summary>Retires the distinct files of the removed rows; a file the ledger doesn't know changes nothing.</summary>
        private async Task<int> RetireAsync(List<UilmFile> removed)
        {
            var fileIds = removed.Where(r => !string.IsNullOrEmpty(r.FileId)).Select(r => r.FileId!).Distinct(StringComparer.Ordinal).ToList();
            if (fileIds.Count == 0) return 0;
            await _storedFiles.RetireAsync(fileIds, _infrastructure.UtcNow() + _infrastructure.Options.RetireDelay).ConfigureAwait(false);
            return fileIds.Count;
        }

        [LoggerMessage(Level = LogLevel.Information, Message = "UILM cleanup {Reason}: removed {RemovedPointers} pointers, retired {RetiredFiles} files ({Subject})")]
        private static partial void LogCleaned(ILogger logger, string reason, string? subject, int removedPointers, int retiredFiles);

        [LoggerMessage(Level = LogLevel.Warning, Message = "UILM cleanup module-deleted skipped: the module name is blank")]
        private static partial void LogBlankModuleName(ILogger logger);

        [LoggerMessage(Level = LogLevel.Warning, Message = "UILM cleanup module-pruned skipped: no modules")]
        private static partial void LogPruneSkipped(ILogger logger);

        [LoggerMessage(Level = LogLevel.Information, Message = "UILM cleanup module-pruned: {Remaining} pointers remain for the next full publish")]
        private static partial void LogPruneRemaining(ILogger logger, int remaining);
    }
}
