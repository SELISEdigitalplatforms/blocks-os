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

        /// <summary>
        /// Opens a job's model scope: with <c>Ai:Provider = BlocksAgents</c> the model is resolved once for the current
        /// project and every AI call of the caller's flow uses it until the scope is disposed, even after the 5-minute
        /// cache entry has expired. A no-op scope otherwise. Dispose it when the job ends (<c>await using</c>). Call it from
        /// the job's own async method: the scope lives in that method's flow and does not reach its caller.
        /// </summary>
        Task<IAsyncDisposable> BeginModelScopeAsync();
    }
}
