using System.Text.RegularExpressions;

namespace Functions.DomainService.TenantApp.Actions
{
    /// <summary>
    /// The one rule for an Action name a function may subscribe to (settings <c>actions[]</c>, checked at save and again
    /// by the Action trigger):
    /// <list type="bullet">
    /// <item><b>Function action</b>: <c>fn.</c> + a declared name. The declared name follows blocks-functions
    /// (contracts <c>actions.ts</c> <c>ACTION_NAME</c> and <c>ACTION_LIMITS.maxNameLength</c>, served as
    /// <c>actions.namePattern</c> / <c>actions.maxNameLength</c> by <c>GET /manage/rules</c>): dotted lower-case words,
    /// 1 to 5 parts, at most 100 characters.</item>
    /// <item><b>Blocks action</b> (the platform catalog, for example <c>iam.user.mfa_changed</c>): the same dotted shape
    /// with 2 to 5 parts; the words after the first may also hold <c>_</c>. At most 100 characters.</item>
    /// </list>
    /// The console checks the same rule (<c>utils/action-name.ts</c>, with the served pattern).
    /// </summary>
    public static partial class ActionNameRules
    {
        public const string FunctionPrefix = "fn.";

        /// <summary>blocks-functions <c>ACTION_LIMITS.maxNameLength</c>; also the most a Blocks action name may hold.</summary>
        public const int MaxNameChars = 100;

        public const string Problem = "an Action name is a Blocks action (dotted lower-case words, for example iam.user.created) or fn. + a declared function action, at most 100 characters after fn.";

        /// <summary>blocks-functions <c>ACTION_NAME</c> without its <c>(?!fn\.)</c> guard (the prefix is taken off first).</summary>
        [GeneratedRegex(@"^[a-z][a-z0-9]*(?:\.[a-z][a-z0-9-]*){0,4}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 50)]
        private static partial Regex DeclaredName();

        [GeneratedRegex(@"^[a-z][a-z0-9]*(?:\.[a-z][a-z0-9_-]*){1,4}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 50)]
        private static partial Regex BlocksName();

        /// <summary>True when <paramref name="name"/> follows the rule.</summary>
        public static bool IsValid(string? name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name.StartsWith(FunctionPrefix, StringComparison.Ordinal)) return IsDeclaredName(name[FunctionPrefix.Length..]);
            return name.Length <= MaxNameChars && Matches(BlocksName(), name);
        }

        /// <summary>A name in <c>.blocks/actions.json</c> (without <c>fn.</c>; the platform adds it).</summary>
        public static bool IsDeclaredName(string? name)
            => !string.IsNullOrEmpty(name) && name.Length <= MaxNameChars && !name.StartsWith(FunctionPrefix, StringComparison.Ordinal) && Matches(DeclaredName(), name);

        private static bool Matches(Regex pattern, string name)
        {
            try
            {
                return pattern.IsMatch(name);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
