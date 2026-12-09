using Localization.DomainService.Repositories;
using System.Globalization;
using System.Text;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// Makes the Keep rule hold in code rather than relying only on the prompt, which a model can ignore.
    /// <list type="bullet">
    /// <item><see cref="RepairCase"/>: a Keep term the model wrote in another letter case or spacing ("Selise" for
    /// the stored "SELISE", "Reg Doc Blocks" for "RegDocBlocks") is rewritten to its stored spelling.</item>
    /// <item><see cref="Mask"/>: a Keep term the model rewrote in the target script ("Portal" → "পোর্টাল") is replaced
    /// in the source by a placeholder for the correction attempt, so the model cannot change it; the placeholder is
    /// then restored to the stored spelling.</item>
    /// </list>
    /// </summary>
    public static class KeepTermEnforcer
    {
        /// <summary>The placeholder name; never a word a model translates, and a "{{…}}" placeholder to the checks.</summary>
        public const string TokenName = "GLOSSARY_KEEP_";

        /// <summary>Added before the final block of the masked attempt.</summary>
        public const string PlaceholderLine =
            "Each {{" + TokenName + "n}} placeholder in the text stands for a name that is never translated: copy every one exactly as written, once, where it belongs in the sentence.";

        /// <summary>
        /// The output with every Keep term that is missing in its stored spelling but present in another letter case
        /// rewritten to the stored spelling. Placeholders and tags are never touched. The output unchanged when there is
        /// nothing to rewrite.
        /// </summary>
        public static string RepairCase(string output, string? targetCulture, IReadOnlyList<GlossaryMatch> ruleMatches)
        {
            if (string.IsNullOrEmpty(output) || ruleMatches == null || ruleMatches.Count == 0) return output;

            var text = NormalizeNfc(output);
            var changed = false;
            foreach (var group in KeepGroups(ruleMatches))
            {
                var stored = GlossaryMatcher.Alternatives(group.Glossary, group.Matches[0].Terminology).ToList();
                foreach (var form in KeepForms(group))
                {
                    // Two stored spellings of the same term ("SELISE" and "Selise"): either is right.
                    if (stored.Any(v => !string.Equals(v, form, StringComparison.Ordinal) && GlossarySpelling.IsSameTerm(v, form)))
                        continue;

                    var searchable = PlaceholderMask.Apply(text);
                    if (TranslationValidator.FindOccurrences(searchable, form, false, targetCulture).Count > 0) continue;

                    // Another case or spacing ("Selise", "Reg Doc Blocks"); last first, so earlier offsets stay valid.
                    foreach (var (start, length) in GlossarySpelling.FindVariants(searchable, form, targetCulture).OrderByDescending(o => o.Start))
                    {
                        text = string.Concat(text.AsSpan(0, start), form, text.AsSpan(start + length));
                        changed = true;
                    }
                }
            }
            return changed ? text : output;
        }

        /// <summary>
        /// The source with every occurrence of the Keep terms that have a <see cref="GlossaryViolationKinds.MissingKeep"/>
        /// violation replaced by a placeholder. Empty (nothing masked) when no such term can be masked safely.
        /// </summary>
        public static KeepMask Mask(string? sourceText, IReadOnlyList<GlossaryMatch> ruleMatches, IReadOnlyList<GlossaryViolationDto> violations)
        {
            var source = sourceText ?? "";
            if (source.Length == 0 || ruleMatches == null || violations == null
                || source.Contains(TokenName, StringComparison.Ordinal))
                return KeepMask.None(source);

            var missingIds = violations
                .Where(v => v.Kind == GlossaryViolationKinds.MissingKeep)
                .Select(v => v.GlossaryId)
                .ToHashSet(StringComparer.Ordinal);
            if (missingIds.Count == 0) return KeepMask.None(source);

            var groups = KeepGroups(ruleMatches).Where(g => missingIds.Contains(g.Glossary.ItemId ?? "")).ToList();
            var occurrences = groups
                .SelectMany(g => g.Matches.Select(m => (Group: g, Match: m)))
                .Where(o => o.Match.Length > 0
                    && o.Match.Start >= 0
                    && o.Match.Start + o.Match.Length <= source.Length
                    && string.Equals(source.Substring(o.Match.Start, o.Match.Length), o.Match.Surface, StringComparison.Ordinal))
                .OrderBy(o => o.Match.Start)
                .ThenByDescending(o => o.Match.Length)
                .ToList();

            var tokenByForm = new Dictionary<string, string>(StringComparer.Ordinal);
            var tokens = new List<(string Token, string Value)>();
            var maskedIds = new HashSet<string>(StringComparer.Ordinal);
            var builder = new StringBuilder(source.Length);
            var next = 0;
            foreach (var (group, match) in occurrences)
            {
                if (match.Start < next) continue; // overlaps the previous one
                var form = TerminologyPromptBuilder.KeepForm(group, match.Surface);
                if (form.Length == 0) continue;
                if (!tokenByForm.TryGetValue(form, out var token))
                {
                    token = "{{" + TokenName + (tokens.Count + 1).ToString(CultureInfo.InvariantCulture) + "}}";
                    tokenByForm[form] = token;
                    tokens.Add((token, form));
                }
                builder.Append(source, next, match.Start - next).Append(token);
                next = match.Start + match.Length;
                maskedIds.Add(group.Glossary.ItemId ?? "");
            }
            if (tokens.Count == 0) return KeepMask.None(source);
            builder.Append(source, next, source.Length - next);
            return new KeepMask(builder.ToString(), tokens, maskedIds);
        }

        private static IEnumerable<TerminologyPromptBuilder.MatchedGlossaryGroup> KeepGroups(IReadOnlyList<GlossaryMatch> ruleMatches) =>
            TerminologyPromptBuilder.GroupByGlossary(ruleMatches).Where(g => g.Matches[0].Terminology.Rule == GlossaryRule.Keep);

        private static IEnumerable<string> KeepForms(TerminologyPromptBuilder.MatchedGlossaryGroup group) => group.Surfaces
            .Select(s => TerminologyPromptBuilder.KeepForm(group, s))
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.Ordinal);

        private static string NormalizeNfc(string value)
        {
            try
            {
                return value.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                return value;
            }
        }
    }

    /// <summary>A source text with Keep terms replaced by placeholders, and how to put them back.</summary>
    public sealed class KeepMask
    {
        private readonly IReadOnlyList<(string Token, string Value)> _tokens;
        private readonly HashSet<string> _glossaryIds;

        internal KeepMask(string text, IReadOnlyList<(string Token, string Value)> tokens, HashSet<string> glossaryIds)
        {
            Text = text;
            _tokens = tokens;
            _glossaryIds = glossaryIds;
        }

        internal static KeepMask None(string text) => new(text, Array.Empty<(string, string)>(), new HashSet<string>(StringComparer.Ordinal));

        /// <summary>The source text with the placeholders.</summary>
        public string Text { get; }

        public bool IsEmpty => _tokens.Count == 0;

        /// <summary>True when the glossary's terms were masked.</summary>
        public bool Covers(string? glossaryId) => _glossaryIds.Contains(glossaryId ?? "");

        /// <summary>The output with each placeholder replaced by the stored spelling of its term.</summary>
        public string Restore(string output)
        {
            var text = output ?? "";
            foreach (var (token, value) in _tokens)
                text = text.Replace(token, value, StringComparison.Ordinal);
            return text;
        }
    }
}
