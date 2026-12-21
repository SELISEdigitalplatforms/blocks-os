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
        public const int MaxFileBytes = 2 * 1024 * 1024;
        public static readonly string FileTooLargeMessage = $"A file is at most {MaxFileBytes / (1024 * 1024)} MiB.";
        public const long MaxTotalBytes = 10L * 1024 * 1024;
        public const int MaxPathLength = 200;
        public const string PackageJson = "package.json";
        public const string InitFile = "init.ts";
        public const string SettingsFolder = ".blocks/";
        public const string FunctionSettingsFolder = ".blocks/functions/";
        public const string MiddlewareSettingsFolder = ".blocks/middleware/";
        /// <summary>The workflow actions function code may send with <c>ctx.send.workflow</c> (sent with the deploy).</summary>
        public const string ActionsFile = ".blocks/actions.json";
        /// <summary>Most sub-folders a NEW file may have under functions/ and middleware/ (the builder's MAX_SUB_FOLDERS; lib/ has no depth limit there).</summary>
        public const int MaxFolderDepth = 3;
        /// <summary>Files saved while the limit was 4 stay readable, movable and deletable (the regexes accept them); only new writes use MaxFolderDepth.</summary>
        private const int LegacyFolderDepth = 4;

        // Id extraction and reads accept up to LegacyFolderDepth sub-folders under functions/ and middleware/, so projects saved
        // at the old limit keep working; Problem refuses new writes deeper than MaxFolderDepth. lib/ has no depth limit (as in the build).
        [GeneratedRegex("^functions/(?:[A-Za-z0-9_-][A-Za-z0-9._-]{0,63}/){0,4}([a-z0-9][a-z0-9-]{0,62})\\.ts$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex FunctionFile();

        [GeneratedRegex("^middleware/(?:[A-Za-z0-9_-][A-Za-z0-9._-]{0,63}/){0,4}([A-Za-z0-9_-]{1,64})\\.ts$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex MiddlewareFile();

        [GeneratedRegex("^lib/(?:[A-Za-z0-9_-][A-Za-z0-9._-]{0,63}/)*[A-Za-z0-9_-][A-Za-z0-9._-]{0,63}\\.ts$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex LibFile();

        [GeneratedRegex("^\\.blocks/functions/([a-z0-9][a-z0-9-]{0,62})\\.json$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex FunctionSettingsFile();

        [GeneratedRegex("^\\.blocks/middleware/([A-Za-z0-9_-]{1,64})\\.json$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex MiddlewareSettingsFile();

        [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex FunctionIdPattern();

        /// <summary>True when the text is a valid function id (the file name of <c>functions/&lt;id&gt;.ts</c>).</summary>
        public static bool IsFunctionId(string? id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            try
            {
                return FunctionIdPattern().IsMatch(id);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        /// <summary>Why a path cannot be WRITTEN (saved, moved to, imported), or null. Stricter than <see cref="ProblemExisting"/> on folder depth.</summary>
        public static string? Problem(string? path)
        {
            var problem = ProblemExisting(path);
            if (problem is not null) return problem;
            return path is not null && SubFolders(path) > MaxFolderDepth ? DepthMessage : null;
        }

        /// <summary>Why an existing path cannot be read, deleted or moved from, or null. Files saved at the old depth (4) still pass.</summary>
        public static string? ProblemExisting(string? path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > MaxPathLength) return $"A path is 1 to {MaxPathLength} characters.";
            if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\') || path.StartsWith('/')) return "No '..', '\\' or leading '/' in a path.";
            if (path is PackageJson or InitFile or ActionsFile) return null;
            return Matches(path) ? null : "TypeScript only: keep files in functions/[folders/]<id>.ts, middleware/[folders/]<name>.ts, lib/[folders/]<name>.ts, init.ts or package.json (at most 3 folders under functions/ and middleware/).";
        }

        private const string DepthMessage = "At most 3 folders under functions/ and middleware/ (functions/a/b/c/<id>.ts).";

        private static int SubFolders(string path)
        {
            var top = path.StartsWith("functions/", StringComparison.Ordinal) || path.StartsWith("middleware/", StringComparison.Ordinal);
            return top ? path.Count(c => c == '/') - 1 : 0;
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

        /// <summary>Like <see cref="Require"/> for a path that already exists (read, discard, delete): old-depth files pass.</summary>
        public static void RequireExisting(string? path)
        {
            var problem = ProblemExisting(path);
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
            var duplicate = DuplicateId(files.Select(f => f.Path));
            if (duplicate is not null) throw FunctionAppException.BadRequest(duplicate);
        }

        /// <summary>
        /// Why two files share an id, or null. Function ids and middleware names are file names (sub-folders only group
        /// files), so <c>functions/a/x.ts</c> and <c>functions/b/x.ts</c> would be the same function.
        /// </summary>
        public static string? DuplicateId(IEnumerable<string> paths)
        {
            var list = paths.ToList();
            var function = list.Select(FunctionIdOf).Where(id => id is not null).GroupBy(id => id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
            if (function is not null) return $"Two files define the function '{function.Key}'; file names are ids and must be unique.";
            var middleware = list.Select(MiddlewareNameOf).Where(id => id is not null).GroupBy(id => id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
            return middleware is null ? null : $"Two files define the middleware '{middleware.Key}'; file names are ids and must be unique.";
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
