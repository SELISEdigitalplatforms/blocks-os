using System.Text.Json;
using System.Text.Json.Nodes;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// The <c>access</c> field of a function settings file: roles and permissions a signed-in caller's token must carry
    /// (blocks-functions build contract <c>functionAccessSchema</c>). <c>{ resource?, roles?, permissions?, roleMatch?: any|all,
    /// permissionMatch?: any|all, combine?: or|and }</c>; each list at most 50 names of at most 128 characters. Only for
    /// visibility private, except <c>{ resource }</c> alone, which a public function keeps. <c>resource</c> (1 to 256 characters, not blank) is the Blocks protected-endpoint check (an IAM
    /// permission) and cannot be combined with the other parts.
    /// </summary>
    public static class WorkspaceAccessRules
    {
        public const string AccessField = "access";
        public const int MaxItems = 50;
        public const int MaxChars = 128;
        public const int MaxResourceChars = 256;
        public const string ResourceField = "resource";

        private const string RolesField = "roles";
        private const string PermissionsField = "permissions";

        private static readonly HashSet<string> Matches = new(StringComparer.Ordinal) { "any", "all" };
        private static readonly HashSet<string> Combines = new(StringComparer.Ordinal) { "or", "and" };
        private static readonly HashSet<string> Public = new(StringComparer.Ordinal) { "public" };

        private const string Shape = "access is { resource?, roles?, permissions?, roleMatch?: any|all, permissionMatch?: any|all, combine?: or|and }.";

        /// <summary>Same text as blocks-functions contracts <c>ACCESS_RESOURCE_LOWERCASE</c>: IAM lowercases resources on edit, the door matches exactly.</summary>
        public const string ResourceLowercaseProblem =
            "access.resource must be lower case (IAM stores resources in lower case). Fix: use fn::orders::create, not fn::Orders::Create.";

        /// <summary>Same text as blocks-functions contracts <c>ACCESS_RESOURCE_EXCLUSIVE</c>.</summary>
        public const string ResourceExclusiveProblem =
            "access.resource cannot be combined with roles, permissions, roleMatch, permissionMatch or combine. Fix: keep only access.resource, or remove it and keep the role / permission lists.";

        public const string PublicProblem =
            "access (roles and permissions) applies only to signed-in callers. Fix: set visibility to private, or keep only access.resource (the function's IAM permission name, ignored while public).";

        private static readonly Dictionary<string, Func<JsonNode?, bool>> Parts = new(StringComparer.Ordinal)
        {
            [ResourceField] = IsResource,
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
            if (access[ResourceField] is JsonValue resource && resource.GetValue<string>() is var text && text != text.ToLowerInvariant())
                return ResourceLowercaseProblem;
            return access.ContainsKey(ResourceField) && access.Count > 1 ? ResourceExclusiveProblem : null;
        }

        /// <summary>
        /// The <c>access.resource</c> of a private function's settings (missing visibility is private), or null when the
        /// settings are not JSON, the function is public, or there is no valid resource.
        /// </summary>
        public static string? ResourceOf(string? content)
        {
            if (string.IsNullOrWhiteSpace(content)) return null;
            JsonObject? settings;
            try
            {
                settings = JsonNode.Parse(content) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
            if (settings is null || IsOneOf(settings["visibility"], Public)) return null;
            var resource = settings[AccessField]?[ResourceField];
            return IsResource(resource) ? resource!.GetValue<string>() : null;
        }

        /// <summary>
        /// access with visibility public (missing visibility is private): only <c>{ resource }</c> is allowed (the permission
        /// name kept while public, ignored at run time); roles, permissions and the rest are refused with the fix.
        /// </summary>
        public static string? VisibilityProblem(JsonObject settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (!settings.ContainsKey(AccessField)) return null;
            var visibility = settings["visibility"];
            var isPublic = visibility is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() == "public";
            var onlyResource = settings[AccessField] is JsonObject access && access.Count == 1 && access.ContainsKey(ResourceField);
            return isPublic && !onlyResource ? PublicProblem : null;
        }

        private static string PartProblem(string key) => key switch
        {
            ResourceField => $"access.resource is a text of 1 to {MaxResourceChars} characters, not blank.",
            RolesField or PermissionsField => $"access.{key} is a list of at most {MaxItems} names of at most {MaxChars} characters.",
            "combine" => "access.combine is or or and.",
            _ => $"access.{key} is any or all.",
        };

        private static bool IsNameList(JsonNode? node)
            => node is JsonArray list && list.Count <= MaxItems && list.All(IsName);

        private static bool IsResource(JsonNode? node)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.String
                && value.GetValue<string>() is { Length: > 0 and <= MaxResourceChars } text && !string.IsNullOrWhiteSpace(text);

        private static bool IsName(JsonNode? node)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { Length: > 0 and <= MaxChars };

        private static bool IsOneOf(JsonNode? node, HashSet<string> allowed)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.String && allowed.Contains(value.GetValue<string>());
    }
}
