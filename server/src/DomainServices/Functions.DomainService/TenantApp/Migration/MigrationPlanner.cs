using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis.Entities.Logic;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Migration
{
    /// <summary>One old function as the migration reads it.</summary>
    public sealed record OldFunction(string Id, string Name, string IndexJs, string PackageJson, bool Public, bool HttpEnabled, IReadOnlyList<string> Actions, OldAccess? Access = null);

    /// <summary>The old trigger's "Only allow some users": roles, permissions, any/all of each, OR/AND between them.</summary>
    public sealed record OldAccess(IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions, bool AllRoles, bool AllPermissions, bool And);

    public sealed record MigratedFunction(string OldId, string Name, string NewId, string File, IReadOnlyList<string> Warnings);

    public sealed record PackageConflict(string Package, IReadOnlyList<string> Versions, string Chosen);

    /// <summary>What the migration does (dry run) or did.</summary>
    public sealed record MigrationReport(
        IReadOnlyList<MigratedFunction> Functions,
        IReadOnlyDictionary<string, string> Packages,
        IReadOnlyList<PackageConflict> Conflicts,
        IReadOnlyList<string> Warnings,
        bool DryRun,
        string? CommitId,
        bool RuntimeSwitched);

    /// <summary>The workspace files of a migration plus its report (nothing stored yet).</summary>
    public sealed record MigrationPlan(IReadOnlyDictionary<string, string> Files, MigrationReport Report);

    /// <summary>
    /// Turns old functions (index.js + package.json each) into the TypeScript workspace: <c>functions/&lt;id&gt;.ts</c>
    /// with <c>// @ts-nocheck</c> first (user 2026-12-02: TypeScript only; old code builds unchanged), a settings file
    /// per function, and one merged package.json. A package with different versions takes the highest and is reported.
    /// </summary>
    public static class MigrationPlanner
    {
        public const string NoCheckLine = "// @ts-nocheck";

        public static MigrationPlan Plan(IReadOnlyList<OldFunction> functions)
        {
            ArgumentNullException.ThrowIfNull(functions);
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var migrated = new List<MigratedFunction>();
            var used = new HashSet<string>(StringComparer.Ordinal);
            var versions = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            var warnings = new List<string>();

            foreach (var function in functions.OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                var id = UniqueId(function.Name, used);
                var file = $"functions/{id}.ts";
                files[file] = NoCheckLine + "\n" + function.IndexJs;
                var functionWarnings = CodeWarnings(function.IndexJs);
                files[WorkspacePathRules.FunctionSettingsPath(id)] = SettingsOf(function, functionWarnings);
                migrated.Add(new MigratedFunction(function.Id, function.Name, id, file, functionWarnings));
                CollectPackages(function, versions, warnings);
            }

            var (packages, conflicts) = Choose(versions);
            files[WorkspacePathRules.PackageJson] = PackageJsonOf(packages);
            return new MigrationPlan(files, new MigrationReport(migrated, packages, conflicts, warnings, true, null, false));
        }

        /// <summary>A function id from a name: lower case letters, digits and '-', max 63, unique.</summary>
        internal static string UniqueId(string name, HashSet<string> used)
        {
            var builder = new StringBuilder();
            foreach (var c in (name ?? string.Empty).ToLowerInvariant())
            {
                if (c is >= 'a' and <= 'z' or >= '0' and <= '9') builder.Append(c);
                else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
            }
            var id = builder.ToString().Trim('-');
            if (id.Length == 0) id = "function";
            if (id.Length > 56) id = id[..56].TrimEnd('-');
            var candidate = id;
            var n = 2;
            while (!used.Add(candidate))
            {
                candidate = $"{id}-{n}";
                n++;
            }
            return candidate;
        }

        private static string SettingsOf(OldFunction function, List<string> warnings)
        {
            var triggers = new JsonArray();
            if (function.HttpEnabled) triggers.Add("http");
            if (function.Actions.Count > 0) triggers.Add("action");
            var settings = new JsonObject
            {
                ["name"] = function.Name,
                ["visibility"] = function.Public ? "public" : "private",
                ["triggers"] = triggers,
            };
            if (function.Actions.Count > 0) settings[WorkspaceSettings.ActionsField] = new JsonArray([.. function.Actions.Select(a => (JsonNode)a)]);
            var access = function.Public ? null : AccessOf(function.Access, warnings);
            if (access is not null) settings[WorkspaceAccessRules.AccessField] = access;
            return settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        /// <summary>
        /// The old roles/permissions as <c>access</c>, or null when both lists are empty. Names that the save check would
        /// refuse (blank, over 128 characters, past 50) are left out and reported.
        /// </summary>
        internal static JsonObject? AccessOf(OldAccess? old, List<string> warnings)
        {
            if (old is null) return null;
            var roles = CleanNames(old.Roles);
            var permissions = CleanNames(old.Permissions);
            if (roles.Count + permissions.Count < old.Roles.Count + old.Permissions.Count)
                warnings.Add($"Some roles or permissions were left out (blank, repeated, longer than {WorkspaceAccessRules.MaxChars} characters, or past {WorkspaceAccessRules.MaxItems}).");
            if (roles.Count == 0 && permissions.Count == 0) return null;
            var access = new JsonObject();
            if (roles.Count > 0) access["roles"] = new JsonArray([.. roles.Select(r => (JsonNode)r)]);
            if (permissions.Count > 0) access["permissions"] = new JsonArray([.. permissions.Select(p => (JsonNode)p)]);
            access["roleMatch"] = old.AllRoles ? "all" : "any";
            access["permissionMatch"] = old.AllPermissions ? "all" : "any";
            access["combine"] = old.And ? "and" : "or";
            return access;
        }

        private static List<string> CleanNames(IReadOnlyList<string> names)
            => [.. names.Select(n => (n ?? string.Empty).Trim())
                .Where(n => n.Length is > 0 and <= WorkspaceAccessRules.MaxChars)
                .Distinct(StringComparer.Ordinal)
                .Take(WorkspaceAccessRules.MaxItems)];

        private static List<string> CodeWarnings(string source)
        {
            var warnings = new List<string>();
            if (source.Contains("module.exports", StringComparison.Ordinal) || source.Contains("require(", StringComparison.Ordinal))
                warnings.Add("Uses CommonJS (module.exports / require); change it to `export default` and `import`.");
            if (!source.Contains("export default", StringComparison.Ordinal))
                warnings.Add("Has no `export default` handler; the function app loads the default export.");
            return warnings;
        }

        private static void CollectPackages(OldFunction function, Dictionary<string, SortedSet<string>> versions, List<string> warnings)
        {
            if (string.IsNullOrWhiteSpace(function.PackageJson)) return;
            try
            {
                if (JsonNode.Parse(function.PackageJson) is not JsonObject root || root["dependencies"] is not JsonObject dependencies) return;
                foreach (var (name, value) in dependencies)
                {
                    var version = value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : string.Empty;
                    if (!versions.TryGetValue(name, out var set))
                    {
                        set = new SortedSet<string>(StringComparer.Ordinal);
                        versions[name] = set;
                    }
                    set.Add(version);
                }
            }
            catch (JsonException)
            {
                warnings.Add($"package.json of '{function.Name}' is not valid JSON; its packages were left out.");
            }
        }

        private static (IReadOnlyDictionary<string, string> Packages, IReadOnlyList<PackageConflict> Conflicts) Choose(Dictionary<string, SortedSet<string>> versions)
        {
            var packages = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var conflicts = new List<PackageConflict>();
            foreach (var (name, set) in versions.OrderBy(v => v.Key, StringComparer.Ordinal))
            {
                var chosen = set.OrderByDescending(VersionKey).First();
                packages[name] = chosen;
                if (set.Count > 1) conflicts.Add(new PackageConflict(name, [.. set], chosen));
            }
            return (packages, conflicts);
        }

        /// <summary>Sort key of a version text (numbers of major.minor.patch; ranges sort by their digits).</summary>
        private static (long, long, long) VersionKey(string version)
        {
            var digits = new string([.. version.Where(c => char.IsDigit(c) || c == '.')]).Split('.', StringSplitOptions.RemoveEmptyEntries);
            long Part(int i) => i < digits.Length && long.TryParse(digits[i], out var n) ? n : 0;
            return (Part(0), Part(1), Part(2));
        }

        private static string PackageJsonOf(IReadOnlyDictionary<string, string> packages)
        {
            var dependencies = new JsonObject();
            foreach (var (name, version) in packages) dependencies[name] = version;
            var root = new JsonObject { ["name"] = "function-app", ["private"] = true, ["dependencies"] = dependencies };
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        /// <summary>The migration's view of an old function entity.</summary>
        public static OldFunction From(FunctionEntity entity, IReadOnlyList<string> actions)
        {
            ArgumentNullException.ThrowIfNull(entity);
            var trigger = entity.Trigger;
            var access = trigger is null
                ? null
                : new OldAccess(trigger.Roles ?? [], trigger.Permissions ?? [], trigger.RoleMatch == MatchMode.All, trigger.PermissionMatch == MatchMode.All, trigger.Combine == AccessCombine.And);
            return new OldFunction(entity.ItemId, entity.Name, entity.Source?.IndexJs ?? string.Empty, entity.Source?.PackageJson ?? string.Empty,
                trigger?.AuthMode == AuthMode.Public, trigger?.HttpEnabled ?? true, actions, access);
        }
    }
}
