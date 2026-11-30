using System.Text.RegularExpressions;
using Blocks.Genesis;

namespace Identifier.DomainService.Preference
{
    /// <summary>
    /// The settings a user may keep through <c>BlocksUserPreference</c>. A fixed list (plus the
    /// per-project <see cref="LanguageViewPrefix"/> family), so the key-value store only ever
    /// holds what a console screen actually reads back.
    /// </summary>
    public static class BlocksUserPreferenceKeys
    {
        /// <summary>The console sidebar: favourites and the order of the apps' blocks.</summary>
        public const string SidebarLayout = "sidebar-layout";

        public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
        {
            SidebarLayout,
        };

        /// <summary>
        /// The Localization (<c>/services/language</c>) table's view, one per project: which
        /// language columns and optional columns are shown. Saved under
        /// <c>language-view:{projectKey}</c>, a row per project, so two tabs on different
        /// projects never overwrite each other's view.
        /// </summary>
        public const string LanguageViewPrefix = "language-view:";

        /// <summary>The key for one project's language view.</summary>
        public static string LanguageView(string projectKey) => LanguageViewPrefix + projectKey;

        // A project key: letters, digits, '-' and '_', so the key can't smuggle in a separator.
        private static readonly Regex _projectKeyPattern =
            new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        /// <summary>True for a fixed key in <see cref="All"/> or a well-formed per-project key.</summary>
        public static bool IsKnown(string? key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            if (All.Contains(key)) return true;
            return key.StartsWith(LanguageViewPrefix, StringComparison.Ordinal)
                && _projectKeyPattern.IsMatch(key[LanguageViewPrefix.Length..]);
        }

        /// <summary>Largest value accepted, in characters. A layout is a few hundred.</summary>
        public const int MaxValueLength = 16 * 1024;
    }

    public class GetBlocksUserPreferenceRequest
    {
        public string Key { get; set; } = string.Empty;
    }

    /// <summary>The caller's value for one key.</summary>
    public class GetBlocksUserPreferenceResponse : BaseResponse
    {
        public string Key { get; set; } = string.Empty;

        /// <summary>The JSON as saved; null when the caller has never saved this key.</summary>
        public string? Value { get; set; }
    }

    public class SaveBlocksUserPreferenceRequest
    {
        public string Key { get; set; } = string.Empty;

        /// <summary>A JSON document; the client owns its shape.</summary>
        public string Value { get; set; } = string.Empty;
    }
}
