using System.Text;
using System.Text.RegularExpressions;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// How a glossary term may be spelled. A term is made of word parts: the words of a name with spaces or hyphens,
    /// and the capitalized parts of a joined name ("RegDocBlocks" is Reg | Doc | Blocks, "HTMLParser" is HTML | Parser).
    /// Between two parts a text may write nothing, one space or one hyphen, so "Reg Doc Blocks", "RegDoc Blocks",
    /// "Reg-Doc-Blocks" and "regdocblocks" are all "RegDocBlocks". Inside a part nothing may be inserted, so "Setup"
    /// (one part) never matches "set up". A run of capitals followed by lowercase letters is read both ways, as the
    /// last capital starting the next word ("HTML Parser") or as the whole run being a word ("DELTA group" for
    /// "DELTAgroup"), see <see cref="Layout"/>. Same rules as the client (utils/glossary-spelling.ts).
    /// </summary>
    internal static class GlossarySpelling
    {
        private static readonly TimeSpan _regexTimeout = TimeSpan.FromMilliseconds(100);

        /// <summary>A separator a text may put between two word parts: a space, a no-break space or a hyphen.</summary>
        public static bool IsPartSeparator(char c) => c is ' ' or '\u00A0' or '-';

        /// <summary>The word parts of a term, in order; separators are dropped. Empty for a blank value.</summary>
        public static List<string> Parts(string? value)
        {
            var parts = new List<string>();
            var text = value ?? "";
            var current = new StringBuilder();
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (IsPartSeparator(c) || JsText.IsWhiteSpace(c))
                {
                    Flush(parts, current);
                    continue;
                }
                if (current.Length > 0 && StartsCapitalizedPart(text, i)) Flush(parts, current);
                current.Append(c);
            }
            Flush(parts, current);
            return parts;
        }

        /// <summary>
        /// The term written without separators, and the offsets in it where a text may put one separator: between two
        /// <see cref="Parts"/>, and also after a run of two or more capitals that lowercase letters follow, so both
        /// "HTML Parser" and "HTMLP arser", or "DELT Agroup" and "DELTA group", are accepted.
        /// </summary>
        public static (string Compact, SortedSet<int> Offsets) Layout(string? value)
        {
            var text = value ?? "";
            var compact = new StringBuilder(text.Length);
            var offsets = new SortedSet<int>();
            var separated = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (IsPartSeparator(c) || JsText.IsWhiteSpace(c))
                {
                    separated = compact.Length > 0;
                    continue;
                }
                if (compact.Length > 0 && (separated || StartsCapitalizedPart(text, i) || EndsCapitalRun(text, i)))
                    offsets.Add(compact.Length);
                separated = false;
                compact.Append(c);
            }
            return (compact.ToString(), offsets);
        }

        /// <summary>The parts written together: "Reg Doc Blocks" → "RegDocBlocks".</summary>
        public static string Compact(string? value) => string.Concat(Parts(value));

        /// <summary>True when two spellings are the same term: the same parts, letter case aside.</summary>
        public static bool IsSameTerm(string? a, string? b)
        {
            var left = Compact(a);
            return left.Length > 0 && string.Equals(left, Compact(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Where a spelling of <paramref name="form"/> other than the exact one starts a word in
        /// <paramref name="text"/> (any position in a no-space language): another letter case, or the parts joined
        /// or split differently. The text is searched as given; callers pass it with placeholders masked.
        /// </summary>
        public static List<(int Start, int Length)> FindVariants(string text, string form, string? targetCulture)
        {
            var found = new List<(int Start, int Length)>();
            var (compact, offsets) = Layout(form);
            if (compact.Length == 0 || string.IsNullOrEmpty(text)) return found;

            var pattern = new StringBuilder();
            for (var i = 0; i < compact.Length; i++)
            {
                if (offsets.Contains(i)) pattern.Append("[ \\u00A0-]?");
                pattern.Append(Regex.Escape(compact[i].ToString()));
            }
            var substring = GlossaryMatcher.IsNoSpaceCulture(targetCulture);
            try
            {
                var regex = new Regex(pattern.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, _regexTimeout);
                for (var match = regex.Match(text); match.Success; match = match.NextMatch())
                {
                    if (string.Equals(match.Value, form, StringComparison.Ordinal)) continue;
                    if (substring || GlossaryMatcher.IsWordStart(text, match.Index)) found.Add((match.Index, match.Length));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return new List<(int Start, int Length)>();
            }
            return found;
        }

        /// <summary>A capital that starts a new part: after a lowercase letter or digit, or a capital followed by lowercase ("HTMLParser").</summary>
        private static bool StartsCapitalizedPart(string text, int i)
        {
            if (i == 0 || !char.IsUpper(text[i])) return false;
            var previous = text[i - 1];
            if (char.IsLower(previous) || char.IsDigit(previous)) return true;
            return char.IsUpper(previous) && i + 1 < text.Length && char.IsLower(text[i + 1]);
        }

        /// <summary>A lowercase letter right after two or more capitals: "DELTAgroup" may be "DELTA group".</summary>
        private static bool EndsCapitalRun(string text, int i) =>
            i >= 2 && char.IsLower(text[i]) && char.IsUpper(text[i - 1]) && char.IsUpper(text[i - 2]);

        private static void Flush(List<string> parts, StringBuilder current)
        {
            if (current.Length == 0) return;
            parts.Add(current.ToString());
            current.Clear();
        }
    }
}
