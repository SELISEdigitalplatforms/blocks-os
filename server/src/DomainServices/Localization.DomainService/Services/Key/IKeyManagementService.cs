using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Events;

namespace Localization.DomainService.Services
{
    public interface IKeyManagementService
    {
        Task<SaveKeyResponse> SaveKeyAsync(Key key);
        Task<ApiResponse> SaveKeysAsync(List<Key> keys);
        Task<GetKeysQueryResponse> GetKeysAsync(GetKeysRequest query);
        Task<GetDuplicateSummaryResponse> GetDuplicateSummaryAsync();
        Task<EnforceUniquenessResponse> EnforceUniquenessAsync();
        Task<GetKeysByKeyNamesResponse> GetKeysByKeyNamesAsync(GetKeysByKeyNamesRequest request);
        Task<GetUilmExportedFilesQueryResponse> GetUilmExportedFilesAsync(GetUilmExportedFilesRequest request);
        Task<GetKeyTimelineQueryResponse> GetKeyTimelineAsync(GetKeyTimelineRequest query);
        Task<bool> GenerateAsync(GenerateUilmFilesEvent command);
        Task<string> GetUilmFile(GetUilmFileRequest request);
        Task<string> GetUilmFile(GetUilmFileRequestForClient request);
        Task<Key?> GetAsync(GetKeyRequest request);
        Task<BaseMutationResponse> DeleteAsync(DeleteKeyRequest request);
        /// <exception cref="BulkKeyTargetException">The filter-form target is over the cap or no longer has ExpectedCount keys.</exception>
        /// <exception cref="Repositories.KeyListException">Resolving the filter timed out.</exception>
        Task<BulkKeyActionResponse> DeleteKeysAsync(DeleteKeysRequest request);
        Task<GetSuggestedGlossariesResponse> GetSuggestedGlossariesAsync(GetSuggestedGlossariesRequest request);
        Task SendTranslateAllEvent(TranslateAllRequest request);
        Task SendTranslateBlocksLanguageKeyEvent(TranslateBlocksLanguageKeyRequest request);
        /// <exception cref="BulkKeyTargetException">The filter-form target is over the cap or no longer has ExpectedCount keys.</exception>
        /// <exception cref="Repositories.KeyListException">Resolving the filter timed out.</exception>
        Task<BulkKeyActionResponse> SendTranslateBlocksLanguageKeysEvent(TranslateBlocksLanguageKeysRequest request);
        Task SendUilmImportEvent(UilmImportRequest request);
        /// <summary>Queues the background analysis of a review (spec #305 §6.4) on the import/export queue.</summary>
        Task SendUilmImportAnalysisEvent(UilmImportAnalysisEvent analysisEvent);
        /// <summary>
        /// Checks an export request, records it as InProgress and queues it. A refused request comes back with
        /// <c>IsSuccess = false</c> and its error codes; nothing is recorded or queued then.
        /// </summary>
        Task<UilmExportResponse> QueueUilmExportAsync(UilmExportRequest request);
        /// <summary>One export record of the caller's project with its effective status; null when there is none.</summary>
        Task<UilmExportedFile?> GetUilmExportAsync(string fileId);
        Task SendGenerateUilmFilesEvent(GenerateUilmFilesRequest request);
        /// <summary>
        /// Translate All. The source language is the tenant's default language (the event's DefaultLanguage only picks
        /// among several defaults); keys changed or deleted while the job ran are skipped and counted.
        /// </summary>
        Task<TranslationRunResult> ChangeAll(TranslateAllEvent request);
        /// <summary>Translate Key: retranslates every culture except the tenant default; see <see cref="ChangeAll"/>.</summary>
        Task<TranslationRunResult> TranslateBlocksLanguageKey(TranslateBlocksLanguageKeyEvent request);
        /// <summary>One bulk Translate Keys event (one batch); see <see cref="ChangeAll"/>.</summary>
        Task<TranslationRunResult> TranslateBlocksLanguageKeys(TranslateBlocksLanguageKeysEvent request);

        /// <summary>
        /// Records one finished batch of a split bulk translate. Returns null while other batches are still
        /// running, otherwise the overall result: whether every batch succeeded and the skipped and not-translated
        /// totals over all batches (a redelivered batch counted once).
        /// </summary>
        Task<TranslationRunResult?> CompleteTranslateBlocksLanguageKeysBatchAsync(TranslateBlocksLanguageKeysEvent request, TranslationRunResult result);
        Task<bool> ImportUilmFile(UilmImportEvent request);
        /// <summary>
        /// Runs one queued export: writes and uploads the file and finishes its record once. Expected failures come back
        /// as a Failed outcome; an unexpected one also comes back in <see cref="UilmExportOutcome.Unexpected"/>.
        /// </summary>
        Task<UilmExportOutcome> RunUilmExportAsync(UilmExportEvent request);
        Task PublishUilmExportNotification(UilmExportOutcome outcome);

        /// <summary>Imports a stored key file and reports what it did (SPEC20 §6.7). A refused file is a result, not a throw.</summary>
        Task<Import.UilmImportResult> ImportUilmFileWithResultAsync(UilmImportEvent request);
        Task PublishTranslateAllNotification(bool response, string? messageCoRelationId, int skippedCount, int notTranslatedCount);
        Task PublishTranslateBlocksLanguageKeyNotification(bool response, string? messageCoRelationId, int skippedCount, int notTranslatedCount);
        Task PublishEnvironmentDataMigrationNotification(bool response, string? messageCoRelationId, string projectKey, string targetedProjectKey);
        Task CreateBulkKeyTimelineEntriesAsync(List<BlocksLanguageKey> keys, string logFrom, string targetedProjectKey);
        Task CreateBulkKeyTimelineEntriesAsync(List<BlocksLanguageKey> keys, List<BlocksLanguageKey> previousKeys, string logFrom, string targetedProjectKey);
        /// <summary>Writes the entries under the given operation id, so several calls appear as one timeline operation.</summary>
        Task CreateBulkKeyTimelineEntriesAsync(IReadOnlyList<BlocksLanguageKey> keys, string logFrom, string targetedProjectKey, string operationId);
        /// <summary>Writes the entries, with previous data, under the given operation id, so several calls appear as one timeline operation.</summary>
        Task CreateBulkKeyTimelineEntriesAsync(IReadOnlyList<BlocksLanguageKey> keys, IReadOnlyList<BlocksLanguageKey> previousKeys, string logFrom, string targetedProjectKey, string operationId);
        Task<BaseMutationResponse> DeleteCollectionsAsync(DeleteCollectionsRequest request);
        Task<BaseMutationResponse> RollbackAsync(RollbackRequest request);
        Task<GetLanguageFileGenerationHistoryResponse> GetLanguageFileGenerationHistoryAsync(GetLanguageFileGenerationHistoryRequest request);
        Task<GetLocalizationTimelineResponse> GetLocalizationTimelineAsync(GetLocalizationTimelineRequest query);
        Task<GetKeyTimelineQueryResponse> GetTimelineByOperationIdAsync(GetTimelineByOperationIdRequest query);
    }
}
