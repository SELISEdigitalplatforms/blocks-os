namespace Localization.DomainService.Services.HelperService
{
    public interface INotificationService
    {
        Task<bool> NotifyExportEvent(bool response, string fileId, string? messageCoRelationId, string tenantId);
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
