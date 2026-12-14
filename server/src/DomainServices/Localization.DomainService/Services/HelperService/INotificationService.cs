using Localization.DomainService.Services;

namespace Localization.DomainService.Services.HelperService
{
    public interface INotificationService
    {
        /// <summary>Sends one export result to the user who asked for it (§6.8 of SPEC23).</summary>
        Task<bool> NotifyExportEvent(UilmExportOutcome outcome);
        /// <summary>
        /// Tells the importing user that a key import ended (receiver <c>language-import-export</c>), matched by
        /// <paramref name="messageCoRelationId"/>, with the result counts.
        /// </summary>
        Task<bool> NotifyImportEvent(bool isSuccess, string? messageCoRelationId, string fileId, Import.UilmImportResult result);
        /// <summary>
        /// Tells the user who started a review that its analysis ended (receiver <c>language-import-export</c>, spec #305
        /// §6.4): <c>Kind: "review"</c>, keyed by the review id, so the import and export listeners ignore it.
        /// </summary>
        Task<bool> NotifyImportReviewEvent(string reviewId, string fileId, string createdBy, bool isReady, string? errorCode);
        /// <param name="skippedCount">Keys not written because they changed or were deleted during translation.</param>
        /// <param name="notTranslatedCount">Keys with a culture left untranslated (answer not sent or empty).</param>
        Task<bool> NotifyTranslateAllEvent(bool response, string? messageCoRelationId, int skippedCount, int notTranslatedCount);
        /// <param name="skippedCount">Keys not written because they changed or were deleted during translation.</param>
        /// <param name="notTranslatedCount">Keys with a culture left untranslated (answer not sent or empty).</param>
        Task<bool> NotifyTranslateBlocksLanguageKeyEvent(bool response, string? messageCoRelationId, int skippedCount, int notTranslatedCount);
        Task<bool> NotifyEnvironmentDataMigrationEvent(bool response, string? messageCoRelationId, string projectKey, string targetedProjectKey);
        Task<bool> NotifyExtensionEvent(bool response, string projectKey);
    }
}
