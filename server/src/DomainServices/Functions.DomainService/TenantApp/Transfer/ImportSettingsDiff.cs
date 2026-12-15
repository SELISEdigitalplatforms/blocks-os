using System.Text.Json;
using System.Text.Json.Nodes;
using Functions.DomainService.TenantApp.Access;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>
    /// The function settings an import adds or changes: new functions, changed triggers, routes and schedules, and
    /// changes of who can call (flagged when a function becomes public), plus IAM permissions it would add.
    /// </summary>
    internal static class ImportSettingsDiff
    {
        public const string Public = "public";
        public const string SignedIn = "signed-in";
        public const string Rules = "rules";
        public const string PermissionPrefix = "permission:";
        private const string AccessChange = "access";
        private const string OtherChange = "other";
        private static readonly string[] Watched = ["triggers", "routes", "schedules"];

        public static IReadOnlyList<ImportSettingsEntry> Compare(IReadOnlyDictionary<string, string> mine, IReadOnlyDictionary<string, string> incoming)
        {
            var mineIds = mine.Keys.Select(WorkspacePathRules.FunctionIdOf).Where(id => id is not null).ToHashSet(StringComparer.Ordinal);
            var ids = incoming.Keys.Select(p => WorkspacePathRules.FunctionIdOf(p) ?? FunctionResourceUsage.FunctionIdOfSettings(p)).Where(id => id is not null).Select(id => id!)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            var result = new List<ImportSettingsEntry>();
            foreach (var id in ids)
            {
                var path = WorkspacePathRules.FunctionSettingsPath(id);
                var entry = CompareOne(id, !mineIds.Contains(id), mine.GetValueOrDefault(path), incoming.GetValueOrDefault(path));
                if (entry is not null) result.Add(entry);
            }
            return result;
        }

        private static ImportSettingsEntry? CompareOne(string id, bool isNew, string? mineText, string? incomingText)
        {
            if (!isNew && (incomingText is null || string.Equals(mineText, incomingText, StringComparison.Ordinal))) return null;
            var before = isNew ? null : Parse(mineText);
            var after = incomingText is null ? before : Parse(incomingText);
            var changes = Watched.Where(field => !SameNode(before?[field], after?[field])).ToList();
            var accessBefore = isNew ? null : AccessOf(before);
            var accessAfter = AccessOf(after);
            if (!isNew && accessBefore != accessAfter) changes.Add(AccessChange);
            if (!isNew && changes.Count == 0 && incomingText is not null) changes.Add(OtherChange);

            var resourceBefore = isNew ? null : WorkspaceAccessRules.ResourceOf(mineText);
            var resourceAfter = WorkspaceAccessRules.ResourceOf(incomingText ?? mineText);
            var newPermission = resourceAfter is not null && resourceAfter != resourceBefore ? resourceAfter : null;
            var looser = accessAfter == Public && accessBefore != Public;
            return new ImportSettingsEntry(id, isNew, changes, accessBefore, accessAfter, looser, newPermission);
        }

        /// <summary>Who can call: public, a permission, role/permission rules, or any signed-in caller (missing visibility is private).</summary>
        internal static string AccessOf(JsonObject? settings)
        {
            if (settings?["visibility"] is JsonValue visibility && visibility.GetValueKind() == JsonValueKind.String && visibility.GetValue<string>() == Public) return Public;
            if (settings?["visibility"] is JsonValue open && open.GetValueKind() == JsonValueKind.String && open.GetValue<string>() == SignedIn) return SignedIn;
            if (settings?[WorkspaceAccessRules.AccessField] is not JsonObject access) return SignedIn;
            if (access[WorkspaceAccessRules.ResourceField] is JsonValue resource && resource.GetValueKind() == JsonValueKind.String)
                return PermissionPrefix + resource.GetValue<string>();
            return access.Count == 0 ? SignedIn : Rules;
        }

        private static bool SameNode(JsonNode? a, JsonNode? b) => JsonNode.DeepEquals(a, b);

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
    }
}
