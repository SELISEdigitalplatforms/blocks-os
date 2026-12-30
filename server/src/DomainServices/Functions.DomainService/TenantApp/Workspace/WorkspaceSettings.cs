using System.Text.Json;
using System.Text.Json.Nodes;
using Functions.DomainService.TenantApp.Actions;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// Function and middleware settings files (<c>.blocks/functions/&lt;id&gt;.json</c>, <c>.blocks/middleware/&lt;name&gt;.json</c>).
    /// Checked strictly at save (<see cref="WorkspaceSettingsRules"/>, same shape as the build contract) and passed to
    /// the build request as they are. OS fills <c>id</c>/<c>name</c>/<c>file</c> from the path and removes its own
    /// field <c>actions</c>.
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

        /// <summary>Why a settings file cannot be saved, or null.</summary>
        public static string? Problem(string path, string content)
        {
            if (!path.StartsWith(WorkspacePathRules.SettingsFolder, StringComparison.Ordinal)) return null;
            if (WorkspacePathRules.SizeOf(content) > MaxSettingsBytes) return "A settings file is at most 64 KiB.";
            if (path == WorkspacePathRules.ActionsFile) return ActionsProblem(content);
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
                ? WorkspaceSettingsRules.FunctionProblem(settings)
                : WorkspaceSettingsRules.MiddlewareProblem(settings);
        }

        /// <summary>
        /// <c>.blocks/actions.json</c>: a JSON array of <c>{ name, label?, payload }</c>. Names and field types are checked in
        /// full by the build; this only refuses what can never be right.
        /// </summary>
        private static string? ActionsProblem(string content)
        {
            JsonArray actions;
            try
            {
                actions = JsonNode.Parse(content) as JsonArray ?? throw new JsonException();
            }
            catch (JsonException)
            {
                return ".blocks/actions.json is a JSON array of { name, label?, payload }.";
            }
            foreach (var item in actions)
            {
                if (item is not JsonObject action || action["name"]?.GetValueKind() != JsonValueKind.String || action["payload"] is not JsonObject)
                    return "Each action in .blocks/actions.json has a name (text) and a payload (field name -> type).";
                if (!ActionNameRules.IsDeclaredName(action["name"]!.GetValue<string>()))
                    return "An action name in .blocks/actions.json is dotted lower-case words (for example order.created), at most 100 characters, not starting with fn. (the platform adds it).";
            }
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
    }
}
