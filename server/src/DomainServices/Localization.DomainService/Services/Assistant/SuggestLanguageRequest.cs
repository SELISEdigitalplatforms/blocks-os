using Blocks.Genesis;

namespace Localization.DomainService.Services
{
    public class SuggestLanguageRequest 
    {
        /// <summary>Longest <see cref="SourceText"/> the endpoint accepts (UTF-16 code units), as /Glossary/Match.</summary>
        public const int MaxSourceTextLength = MatchGlossaryRequest.MaxTextLength;
        /// <summary><see cref="ElementDetailContext"/> is never rejected; the prompt keeps its first 1,000 sanitized characters.</summary>
        public const int MaxDetailContextLength = 1000;
        /// <summary>Longest <see cref="ElementApplicationContext"/> the endpoint accepts: the module description limit.</summary>
        public const int MaxApplicationContextLength = ModuleValidator.MaxDescriptionLength;
        /// <summary>Longest language name the endpoint accepts, as the language name limit.</summary>
        public const int MaxLanguageNameLength = 100;
        /// <summary>Most <see cref="GlossaryIds"/> the endpoint accepts, as /Glossary/Match.</summary>
        public const int MaxGlossaryIds = MatchGlossaryRequest.MaxGlossaryIds;

        /// <summary>True for a finite temperature between 0 and 1, the range Azure OpenAI is called with.</summary>
        public static bool IsValidTemperature(double temperature) =>
            double.IsFinite(temperature) && temperature >= 0 && temperature <= 1;

        public string? ElementType { get; set; }
        public string? ElementApplicationContext { get; set; }
        public string? ElementDetailContext { get; set; }
        public double? Temperature { get; set; }
        public int? MaxCharacterLength { get; set; } = 0;
        public string SourceText { get; set; }
        public string DestinationLanguage { get; set; }
        public string CurrentLanguage { get; set; }
        public List<string>? GlossaryIds { get; set; }
        public string? ModuleId { get; set; }
        public string? DestinationLanguageCode { get; set; }
        /// <summary>Source culture code; zh, ja, th, lo, km and my match glossary terms as substrings.</summary>
        public string? CurrentLanguageCode { get; set; }
    }
}
