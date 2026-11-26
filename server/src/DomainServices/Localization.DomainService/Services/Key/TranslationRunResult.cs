namespace Localization.DomainService.Services
{
    /// <summary>
    /// How a translation job (Translate All, Translate Key, bulk Translate Keys) ended.
    /// </summary>
    /// <param name="Succeeded">The job ran to the end.</param>
    /// <param name="SkippedCount">Keys not written because they changed or were deleted after they were read.</param>
    /// <param name="NotTranslatedCount">Keys with at least one culture left untranslated because its answer was not sent or came back empty.</param>
    /// <param name="SourceLanguage">The tenant default language the job translated from; null when it could not be resolved.</param>
    public sealed record TranslationRunResult(bool Succeeded, int SkippedCount, int NotTranslatedCount, string? SourceLanguage)
    {
        /// <summary>A job that ended before writing anything.</summary>
        public static TranslationRunResult Failed(string? sourceLanguage = null) => new(false, 0, 0, sourceLanguage);
    }
}
