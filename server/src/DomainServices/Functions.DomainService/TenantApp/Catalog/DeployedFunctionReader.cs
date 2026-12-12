using System.Text.Json;
using System.Text.Json.Nodes;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Catalog
{
    /// <summary>Reads a function's build entry (<see cref="WorkspaceSettings.FunctionEntry"/>) into a <see cref="DeployedFunctionView"/>.</summary>
    public static class DeployedFunctionReader
    {
        public const string Public = "public";
        public const string SignedIn = "signed-in";
        /// <summary>Stored value of the level shown as "Restricted" (the function's permission is needed).</summary>
        public const string Private = "private";
        public const string HttpTrigger = "http";

        private const string Any = "any";

        public static DeployedFunctionView Of(string functionId, string file, string? settings)
        {
            var entry = WorkspaceSettings.FunctionEntry(functionId, file, settings);
            var stored = Text(entry["visibility"]);
            var visibility = stored is Public or SignedIn ? stored : Private;
            return new DeployedFunctionView(
                functionId,
                Text(entry["name"]) ?? functionId,
                visibility,
                Texts(entry["triggers"]),
                RoutesOf(entry["routes"]),
                visibility == Private ? AccessOf(entry[WorkspaceAccessRules.AccessField]) : null);
        }

        private static List<FunctionRouteView> RoutesOf(JsonNode? node)
        {
            if (node is not JsonArray routes) return [];
            return [.. routes.OfType<JsonObject>()
                .Select(r => (Method: Text(r["method"]), Path: Text(r["path"])))
                .Where(r => !string.IsNullOrEmpty(r.Method) && !string.IsNullOrEmpty(r.Path))
                .Select(r => new FunctionRouteView(r.Method!, r.Path!))];
        }

        private static FunctionAccessView? AccessOf(JsonNode? node)
        {
            if (node is not JsonObject access) return null;
            return new FunctionAccessView(
                Texts(access["roles"]), Texts(access["permissions"]),
                Text(access["roleMatch"]) ?? Any, Text(access["permissionMatch"]) ?? Any, Text(access["combine"]) ?? "or",
                Text(access[WorkspaceAccessRules.ResourceField]));
        }

        private static List<string> Texts(JsonNode? node)
            => node is JsonArray list ? [.. list.Select(Text).OfType<string>()] : [];

        private static string? Text(JsonNode? node)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
    }
}
