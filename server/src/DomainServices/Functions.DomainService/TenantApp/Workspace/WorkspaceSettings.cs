using System.Text.Json;
using System.Text.Json.Nodes;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// Function and middleware settings files (<c>.blocks/functions/&lt;id&gt;.json</c>, <c>.blocks/middleware/&lt;name&gt;.json</c>).
    /// OS checks only what it needs and passes the rest through to the build request unchanged, so new contract
    /// fields (tags, skipMiddleware, middleware phases and match) need no OS change; the builder validates them.
    /// OS fills <c>id</c>/<c>name</c>/<c>file</c> from the path and removes its own field <c>actions</c>.
    /// </summary>
    public static class WorkspaceSettings
    {
        public const int MaxSettingsBytes = 64 * 1024;

        /// <summary>OS-only: the Action names a function subscribes to (routed to the inbox, not sent to the builder).</summary>
        public const string ActionsField = "actions";
        private const string PhasesField = "phases";
        private const string OrderField = "order";
        private const string TriggersField = "triggers";
        private const string VisibilityField = "visibility";

        private static readonly HashSet<string> Visibilities = new(StringComparer.Ordinal) { "public", "private" };
        private static readonly HashSet<string> Phases = new(StringComparer.Ordinal) { "before", "after", "error" };

        /// <summary>Why a settings file cannot be saved, or null.</summary>
        public static string? Problem(string path, string content)
        {
            if (!path.StartsWith(WorkspacePathRules.SettingsFolder, StringComparison.Ordinal)) return null;
            if (WorkspacePathRules.SizeOf(content) > MaxSettingsBytes) return "A settings file is at most 64 KiB.";
            JsonObject settings;
            try
            {
                settings = JsonNode.Parse(content) as JsonObject ?? throw new JsonException();
            }
            catch (JsonException)
            {
                return "A settings file is one JSON object.";
            }
            return path.StartsWith(WorkspacePathRules.FunctionSettingsFolder, StringComparison.Ordinal)
                ? FunctionProblem(settings)
                : MiddlewareProblem(settings);
        }

        private static string? FunctionProblem(JsonObject settings)
        {
            if (settings[VisibilityField] is { } visibility && !Visibilities.Contains(visibility.GetValueKind() == JsonValueKind.String ? visibility.GetValue<string>() : string.Empty))
                return "visibility is public or private.";
            foreach (var list in new[] { TriggersField, "tags", "skipMiddleware", ActionsField })
            {
                if (settings[list] is { } node && !IsStringArray(node)) return $"{list} is a list of texts.";
            }
            return null;
        }

        private static string? MiddlewareProblem(JsonObject settings)
        {
            // The build contract takes a whole number (z.number().int()); 1.5 would pass here and fail the build.
            if (settings[OrderField] is not JsonValue order || order.GetValueKind() != JsonValueKind.Number || !order.TryGetValue<int>(out _))
                return "order is a whole number.";
            if (settings[PhasesField] is not JsonArray phases || phases.Count == 0
                || phases.Any(p => p is null || p.GetValueKind() != JsonValueKind.String || !Phases.Contains(p.GetValue<string>())))
                return "phases lists before, after and/or error.";
            if (settings["match"] is { } match && match is not JsonObject) return "match is an object.";
            return null;
        }

        /// <summary>The build entry of a function: the settings plus id, name and file; defaults private / http.</summary>
        public static JsonObject FunctionEntry(string functionId, string file, string? content)
        {
            var entry = Parse(content);
            entry.Remove(ActionsField);
            entry["id"] = functionId;
            entry["file"] = file;
            if (entry["name"] is null) entry["name"] = functionId;
            if (entry[VisibilityField] is null) entry[VisibilityField] = "private";
            if (entry[TriggersField] is null) entry[TriggersField] = new JsonArray("http");
            return entry;
        }

        /// <summary>The build entry of a middleware: the settings plus name and file.</summary>
        public static JsonObject MiddlewareEntry(string name, string file, string? content)
        {
            var entry = Parse(content);
            entry["name"] = name;
            entry["file"] = file;
            if (entry[OrderField] is null) entry[OrderField] = 100;
            if (entry[PhasesField] is null) entry[PhasesField] = new JsonArray("before");
            return entry;
        }

        /// <summary>The Action names a function subscribes to (empty when none or when it has no action trigger).</summary>
        public static IReadOnlyList<string> ActionsOf(string? content)
        {
            var settings = Parse(content);
            var triggers = settings[TriggersField] as JsonArray;
            var hasAction = triggers?.Any(t => t?.GetValueKind() == JsonValueKind.String && t.GetValue<string>() == "action") == true;
            if (!hasAction || settings[ActionsField] is not JsonArray actions) return [];
            return [.. actions.Where(a => a?.GetValueKind() == JsonValueKind.String).Select(a => a!.GetValue<string>())];
        }

        private static JsonObject Parse(string? content)
        {
            if (string.IsNullOrWhiteSpace(content)) return [];
            try
            {
                return JsonNode.Parse(content) as JsonObject ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        private static bool IsStringArray(JsonNode node)
            => node is JsonArray array && array.All(item => item?.GetValueKind() == JsonValueKind.String);
    }
}
