using System.Text;
using System.Text.RegularExpressions;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// The fixed workspace layout (same limits as the builder's validate step): <c>functions/&lt;id&gt;.ts</c>,
    /// <c>middleware/&lt;name&gt;.ts</c>, <c>lib/**.ts</c>, <c>init.ts</c>, <c>package.json</c> (TypeScript only, user 2026-12-02),
    /// and the OS settings files <c>.blocks/functions/&lt;id&gt;.json</c> and <c>.blocks/middleware/&lt;name&gt;.json</c>.
    /// </summary>
    public static partial class WorkspacePathRules
    {
        public const int MaxFiles = 2000;
        public const int MaxFileBytes = 512 * 1024;
        public const long MaxTotalBytes = 10L * 1024 * 1024;
        public const int MaxPathLength = 200;
        public const string PackageJson = "package.json";
        public const string InitFile = "init.ts";
        public const string SettingsFolder = ".blocks/";
        public const string FunctionSettingsFolder = ".blocks/functions/";
        public const string MiddlewareSettingsFolder = ".blocks/middleware/";

        [GeneratedRegex("^functions/([a-z0-9][a-z0-9-]{0,62})\\.ts$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex FunctionFile();

        [GeneratedRegex("^middleware/([A-Za-z0-9_-]{1,64})\\.ts$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex MiddlewareFile();

        [GeneratedRegex("^lib/([A-Za-z0-9_-][A-Za-z0-9._-]*/)*[A-Za-z0-9_-][A-Za-z0-9._-]*\\.ts$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex LibFile();

        [GeneratedRegex("^\\.blocks/functions/([a-z0-9][a-z0-9-]{0,62})\\.json$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex FunctionSettingsFile();

        [GeneratedRegex("^\\.blocks/middleware/([A-Za-z0-9_-]{1,64})\\.json$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex MiddlewareSettingsFile();

        /// <summary>Why the path cannot be used, or null when it can.</summary>
        public static string? Problem(string? path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > MaxPathLength) return $"A path is 1 to {MaxPathLength} characters.";
            if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\') || path.StartsWith('/')) return "No '..', '\\' or leading '/' in a path.";
            if (path is PackageJson or InitFile) return null;
            return Matches(path) ? null : "TypeScript only: keep files in functions/<id>.ts, middleware/<name>.ts, lib/**.ts, init.ts or package.json.";
        }

        private static bool Matches(string path)
        {
            try
            {
                return FunctionFile().IsMatch(path) || MiddlewareFile().IsMatch(path) || LibFile().IsMatch(path)
                    || FunctionSettingsFile().IsMatch(path) || MiddlewareSettingsFile().IsMatch(path);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        public static void Require(string? path)
        {
            var problem = Problem(path);
            if (problem is not null) throw FunctionAppException.BadRequest(problem);
        }

        /// <summary>The function id of <c>functions/&lt;id&gt;.ts</c>, or null.</summary>
        public static string? FunctionIdOf(string path) => GroupOf(FunctionFile(), path);

        /// <summary>The middleware name of <c>middleware/&lt;name&gt;.ts</c>, or null.</summary>
        public static string? MiddlewareNameOf(string path) => GroupOf(MiddlewareFile(), path);

        public static string FunctionSettingsPath(string functionId) => FunctionSettingsFolder + functionId + ".json";
        public static string MiddlewareSettingsPath(string name) => MiddlewareSettingsFolder + name + ".json";

        /// <summary>True for files the builder gets (not OS settings, not package.json).</summary>
        public static bool IsSource(string path) => !path.StartsWith(SettingsFolder, StringComparison.Ordinal) && path != PackageJson;

        public static int SizeOf(string content) => Encoding.UTF8.GetByteCount(content);

        /// <summary>Limits of a whole snapshot: file count and total size.</summary>
        public static void RequireSnapshot(IReadOnlyCollection<WorkspaceFileRef> files)
        {
            ArgumentNullException.ThrowIfNull(files);
            if (files.Count > MaxFiles) throw FunctionAppException.BadRequest($"A workspace holds at most {MaxFiles} files.");
            if (files.Sum(f => (long)f.Size) > MaxTotalBytes) throw FunctionAppException.BadRequest("A workspace holds at most 10 MiB.");
        }

        private static string? GroupOf(Regex regex, string path)
        {
            try
            {
                var match = regex.Match(path);
                return match.Success ? match.Groups[1].Value : null;
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }
    }
}
