using System.Text.Json;
using System.Text.Json.Nodes;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>
    /// The <c>dependencies</c> of package.json in an import: new packages, newer versions and older versions (the older
    /// one is not taken unless the user picks it). The merge keeps everything else of the draft's package.json.
    /// </summary>
    internal static class ImportPackages
    {
        private const string Dependencies = "dependencies";
        private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

        /// <summary>Why the incoming package.json cannot be used, or null.</summary>
        public static string? Problem(string? incoming)
        {
            if (incoming is null) return null;
            if (Parse(incoming) is not { } json) return "package.json in the import is not a JSON object.";
            return DependenciesOf(json) is null ? "package.json in the import: dependencies must map package names to version texts." : null;
        }

        public static IReadOnlyList<ImportPackageEntry> Compare(string? mine, string? incoming)
        {
            var theirs = DependenciesOf(Parse(incoming)) ?? [];
            var ours = DependenciesOf(Parse(mine)) ?? [];
            var result = new List<ImportPackageEntry>();
            foreach (var (name, version) in theirs.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!ours.TryGetValue(name, out var here)) result.Add(new ImportPackageEntry(name, ImportPackageKind.Add, null, version));
                else if (here != version) result.Add(new ImportPackageEntry(name, IsOlder(version, here) ? ImportPackageKind.Older : ImportPackageKind.Update, here, version));
            }
            return result;
        }

        /// <summary>
        /// The draft's package.json with the taken packages set to their incoming versions; the incoming package.json when
        /// the draft has none; null when nothing changes. 400 when the draft's package.json is not JSON and a package is taken.
        /// </summary>
        public static string? Merge(string? mine, string? incoming, IReadOnlyCollection<string> take)
        {
            ArgumentNullException.ThrowIfNull(take);
            if (incoming is null || take.Count == 0) return null;
            if (mine is null) return incoming;
            var json = Parse(mine) ?? throw FunctionAppException.BadRequest("Your draft's package.json is not valid JSON. Fix it first, then import the packages.");
            var theirs = DependenciesOf(Parse(incoming)) ?? [];
            if (json[Dependencies] is not JsonObject dependencies)
            {
                dependencies = [];
                json[Dependencies] = dependencies;
            }
            foreach (var name in take.Where(theirs.ContainsKey)) dependencies[name] = theirs[name];
            var merged = json.ToJsonString(Indented) + "\n";
            return string.Equals(merged, mine, StringComparison.Ordinal) ? null : merged;
        }

        private static JsonObject? Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                return JsonNode.Parse(text) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static Dictionary<string, string>? DependenciesOf(JsonObject? json)
        {
            var node = json?[Dependencies];
            if (node is null) return [];
            if (node is not JsonObject dependencies) return null;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, value) in dependencies)
            {
                if (value is not JsonValue text || text.GetValueKind() != JsonValueKind.String) return null;
                result[name] = text.GetValue<string>();
            }
            return result;
        }

        /// <summary>True when <paramref name="incoming"/> is a lower version than <paramref name="here"/> (both x.y.z after ^, ~ or =).</summary>
        internal static bool IsOlder(string incoming, string here)
        {
            var a = Numbers(incoming);
            var b = Numbers(here);
            if (a is null || b is null) return false;
            for (var i = 0; i < 3; i++)
            {
                if (a[i] != b[i]) return a[i] < b[i];
            }
            return false;
        }

        private static long[]? Numbers(string version)
        {
            var core = version.Trim().TrimStart('^', '~', '=', 'v').Split(['-', '+'])[0];
            var parts = core.Split('.');
            if (parts.Length != 3) return null;
            var numbers = new long[3];
            for (var i = 0; i < 3; i++)
            {
                if (!long.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out numbers[i])) return null;
            }
            return numbers;
        }
    }
}
