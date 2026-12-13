namespace Localization.DomainService.Services
{
    public interface IAssistantService
    {
        Task<string> AiCompletion(AiCompletionRequest request);
        Task<SuggestionResult> SuggestTranslation(SuggestLanguageRequest query);

        /// <summary>
        /// Background translation of many (key, language) items (Translate All and bulk translate): batched AI calls of
        /// at most <see cref="TranslationBatching.KeysPerAiCall"/> items when glossary enforcement is on, today's
        /// <see cref="SuggestTranslation(SuggestLanguageRequest)"/> per item otherwise. <see cref="BatchSuggestionResult.Results"/>
        /// has one result per query, in the same order. Never throws for a bad model answer.
        /// </summary>
        Task<BatchSuggestionResult> SuggestTranslations(IReadOnlyList<SuggestLanguageRequest> queries);
    }
}
