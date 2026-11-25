namespace Localization.DomainService.Services
{
    public class SuggestionResult
    {
        public string? Content { get; set; }
        public bool Validated { get; set; }
        public List<AppliedTerm> AppliedTerms { get; set; } = new();
        public List<GlossaryViolationDto> GlossaryViolations { get; set; } = new();
        public List<MissingGlossaryTranslation> MissingGlossaryTranslations { get; set; } = new();

        /// <summary>
        /// True when the suggestion ended without any Azure OpenAI request because no call-gate slot became free within
        /// the gate wait allowance (<c>TranslationGateWaitSeconds</c>); <see cref="Content"/> is then null. The key was
        /// never sent, so callers may retry it instead of treating it as an empty answer.
        /// </summary>
        public bool NotSent { get; set; }
    }
}
