using System.Text.Json;
using System.Text.Json.Nodes;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// The <c>access</c> field of a function settings file: roles and permissions a signed-in caller's token must carry
    /// (blocks-functions build contract). <c>{ roles?, permissions?, roleMatch?: any|all, permissionMatch?: any|all,
    /// combine?: or|and }</c>; each list at most 50 names of at most 128 characters. Only for visibility private.
    /// </summary>
    public static class WorkspaceAccessRules
    {
        public const string AccessField = "access";
        public const int MaxItems = 50;
        public const int MaxChars = 128;

        private const string RolesField = "roles";
        private const string PermissionsField = "permissions";

        private static readonly HashSet<string> Matches = new(StringComparer.Ordinal) { "any", "all" };
        private static readonly HashSet<string> Combines = new(StringComparer.Ordinal) { "or", "and" };

        private const string Shape = "access is { roles?, permissions?, roleMatch?: any|all, permissionMatch?: any|all, combine?: or|and }.";

        public const string PublicProblem =
            "access (roles and permissions) applies only to signed-in callers. Fix: set visibility to private, or remove access.";

        private static readonly Dictionary<string, Func<JsonNode?, bool>> Parts = new(StringComparer.Ordinal)
        {
            [RolesField] = IsNameList,
            [PermissionsField] = IsNameList,
            ["roleMatch"] = n => IsOneOf(n, Matches),
            ["permissionMatch"] = n => IsOneOf(n, Matches),
            ["combine"] = n => IsOneOf(n, Combines),
        };

        /// <summary>Why an <c>access</c> value cannot be saved, or null.</summary>
        public static string? Problem(JsonNode? node)
        {
            if (node is not JsonObject access) return Shape;
            foreach (var (key, value) in access)
            {
                if (!Parts.TryGetValue(key, out var check)) return $"access.{key} is not known. {Shape}";
                if (!check(value)) return PartProblem(key);
            }
            return null;
        }

        /// <summary>access with visibility public (missing visibility is private): refused with the fix.</summary>
        public static string? VisibilityProblem(JsonObject settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (!settings.ContainsKey(AccessField)) return null;
            var visibility = settings["visibility"];
            var isPublic = visibility is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() == "public";
            return isPublic ? PublicProblem : null;
        }

        private static string PartProblem(string key) => key switch
        {
            RolesField or PermissionsField => $"access.{key} is a list of at most {MaxItems} names of at most {MaxChars} characters.",
            "combine" => "access.combine is or or and.",
            _ => $"access.{key} is any or all.",
        };

        private static bool IsNameList(JsonNode? node)
            => node is JsonArray list && list.Count <= MaxItems && list.All(IsName);

        private static bool IsName(JsonNode? node)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { Length: > 0 and <= MaxChars };

        private static bool IsOneOf(JsonNode? node, HashSet<string> allowed)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.String && allowed.Contains(value.GetValue<string>());
    }
}
