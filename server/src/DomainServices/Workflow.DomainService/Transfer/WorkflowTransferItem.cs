using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.Genesis.Entities.Logic;
using MongoDB.Bson;
using Workflow.DomainService.Utils;

namespace Workflow.DomainService.Transfer
{
    /// <summary>
    /// One workflow in the export file (spec #284 6.1, camelCase JSON). Built from the masked (view) draft only; never
    /// carries pinData, client secrets, publish metadata, audit fields, versions or executions.
    /// </summary>
    public sealed class WorkflowTransferItem
    {
        /// <summary>The source workflow id: used only inside the file (alert remap), never as a target id.</summary>
        public string? SourceId { get; set; }

        public string Name { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string? OrganizationId { get; set; }

        public IReadOnlyList<string>? Tags { get; set; }

        public string? Language { get; set; }

        public WorkflowTransferSettings Settings { get; set; } = new();

        public IReadOnlyList<WorkflowTransferNode> Nodes { get; set; } = [];

        public IReadOnlyList<WorkflowTransferEdge> Edges { get; set; } = [];

        /// <summary>The item of a workflow (call <see cref="WorkflowProcessor.Sanitize(WorkflowEntity)"/> first).</summary>
        public static WorkflowTransferItem From(WorkflowEntity workflow)
        {
            ArgumentNullException.ThrowIfNull(workflow);
            var alert = workflow.Settings?.Alert;
            return new WorkflowTransferItem
            {
                SourceId = workflow.ItemId,
                Name = workflow.Name ?? string.Empty,
                Description = workflow.Description ?? string.Empty,
                OrganizationId = workflow.OrganizationId,
                Tags = workflow.Tags,
                Language = workflow.Language,
                Settings = new WorkflowTransferSettings
                {
                    Alert = alert is null
                        ? null
                        : new WorkflowTransferAlert { IsEnabled = alert.IsEnabled, Mode = alert.Mode.ToString(), WorkflowId = alert.WorkflowId },
                },
                Nodes = (workflow.Nodes ?? []).Where(n => n is not null).Select(WorkflowTransferNode.From).ToList(),
                Edges = (workflow.Edges ?? []).Where(e => e is not null).Select(e => new WorkflowTransferEdge
                {
                    Id = e.Id,
                    Source = e.Source,
                    Target = e.Target,
                    SourceHandle = e.SourceHandle,
                    TargetHandle = e.TargetHandle,
                }).ToList(),
            };
        }

        /// <summary>The item as the JSON object the file holds.</summary>
        public JsonObject ToJson() => JsonSerializer.SerializeToNode(this, DataTransferJson.Options)!.AsObject();
    }

    public sealed class WorkflowTransferSettings
    {
        public WorkflowTransferAlert? Alert { get; set; }
    }

    public sealed class WorkflowTransferAlert
    {
        public bool IsEnabled { get; set; } = true;

        public string Mode { get; set; } = nameof(WorkflowAlertMode.Workflow);

        public string? WorkflowId { get; set; }
    }

    public sealed class WorkflowTransferNode
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Category { get; set; } = string.Empty;

        public string Type { get; set; } = string.Empty;

        public string Version { get; set; } = string.Empty;

        public WorkflowTransferPosition Position { get; set; } = new();

        public WorkflowTransferHandle? Handle { get; set; }

        public JsonObject Parameters { get; init; } = [];

        public JsonObject Settings { get; init; } = [];

        internal static WorkflowTransferNode From(NodeEntity node)
        {
            var parameters = ToJsonObject(node.Parameters);
            // Never written (6.1): the Data Action's old project keys and the schedule's item id (publish creates it).
            if (string.Equals(node.Type, "dataAction", StringComparison.OrdinalIgnoreCase))
            {
                WorkflowTransferPaths.RemoveKeys(parameters, "projectShortKey", "apiBaseUrl");
            }
            else if (string.Equals(node.Type, "schedule", StringComparison.OrdinalIgnoreCase))
            {
                WorkflowTransferPaths.RemoveKeys(parameters, "scheduleItemId");
            }

            return new WorkflowTransferNode
            {
                Id = node.Id,
                Name = node.Name,
                Category = node.Category,
                Type = node.Type,
                Version = node.Version,
                Position = new WorkflowTransferPosition { X = node.Position?.X ?? 0, Y = node.Position?.Y ?? 0 },
                Handle = node.Handle is null ? null : new WorkflowTransferHandle { Sources = node.Handle.Sources ?? [], Targets = node.Handle.Targets ?? [] },
                Parameters = parameters,
                Settings = ToJsonObject(node.Settings),
            };
        }

        private static JsonObject ToJsonObject(BsonDocument? document) =>
            document is null ? [] : JsonNode.Parse(BsonJsonConverter.ToJsonElement(document).GetRawText()) as JsonObject ?? [];
    }

    public sealed class WorkflowTransferPosition
    {
        public double X { get; set; }

        public double Y { get; set; }
    }

    public sealed class WorkflowTransferHandle
    {
        public IReadOnlyList<Dictionary<string, string>> Sources { get; set; } = [];

        public IReadOnlyList<Dictionary<string, string>> Targets { get; set; } = [];
    }

    public sealed class WorkflowTransferEdge
    {
        public string Id { get; set; } = string.Empty;

        public string Source { get; set; } = string.Empty;

        public string Target { get; set; } = string.Empty;

        public string SourceHandle { get; set; } = string.Empty;

        public string TargetHandle { get; set; } = string.Empty;
    }

    /// <summary>
    /// The field paths of 6.1: item properties by name (<c>description</c>, <c>settings.alert.workflowId</c>) and node
    /// values as <c>nodes[&lt;nodeId&gt;].parameters.&lt;key&gt;[.&lt;subkey&gt;]</c> (edges as <c>edges[&lt;edgeId&gt;]</c>).
    /// Paths only: no value is ever put in one.
    /// </summary>
    internal static class WorkflowTransferPaths
    {
        public const string Nodes = "nodes";
        public const string Edges = "edges";
        public const string Parameters = "parameters";

        /// <summary>The path of a node (or edge) in its list: its id, or its index when it has none.</summary>
        public static string Element(string list, JsonNode? element, int index)
        {
            var id = element is JsonObject obj ? Text(obj["id"]) : null;
            return $"{list}[{(string.IsNullOrEmpty(id) ? index.ToString(CultureInfo.InvariantCulture) : id)}]";
        }

        public static string Parameter(string nodeId, string key) => $"{Nodes}[{nodeId}].{Parameters}.{key}";

        public static string Child(string path, string key) => path.Length == 0 ? key : path + "." + key;

        /// <summary>Each string value of the item with its path, in document order.</summary>
        public static void ForEachString(JsonObject item, Action<string, string> visit)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(visit);
            foreach (var (path, value) in Children(item, string.Empty))
            {
                Visit(path, value, visit);
            }
        }

        /// <summary>
        /// The paths that hold a non-empty value in <paramref name="stored"/> and are null, empty or absent in
        /// <paramref name="view"/>: what view masking cleared. Names only are compared and returned.
        /// </summary>
        public static IReadOnlyList<string> Cleared(JsonObject stored, JsonObject view)
        {
            ArgumentNullException.ThrowIfNull(stored);
            ArgumentNullException.ThrowIfNull(view);
            var paths = new List<string>();
            Compare(string.Empty, stored, view, paths);
            return paths;
        }

        public static string? Text(JsonNode? node) =>
            node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

        /// <summary>The value of <paramref name="key"/> in any letter case, as the node parameter classes read it.</summary>
        public static bool TryGet(JsonObject? obj, string key, out string actualKey, out JsonNode? value)
        {
            foreach (var (name, child) in obj ?? [])
            {
                if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
                {
                    actualKey = name;
                    value = child;
                    return true;
                }
            }

            actualKey = key;
            value = null;
            return false;
        }

        /// <summary>Removes the keys in any letter case.</summary>
        public static void RemoveKeys(JsonObject obj, params string[] keys)
        {
            ArgumentNullException.ThrowIfNull(obj);
            foreach (var name in obj.Select(p => p.Key).Where(n => keys.Any(k => string.Equals(n, k, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                obj.Remove(name);
            }
        }

        private static IEnumerable<(string Path, JsonNode? Value)> Children(JsonObject obj, string path)
        {
            foreach (var (key, value) in obj)
            {
                if (path.Length == 0 && value is JsonArray list && (key == Nodes || key == Edges))
                {
                    for (var i = 0; i < list.Count; i++)
                    {
                        yield return (Element(key, list[i], i), list[i]);
                    }
                }
                else
                {
                    yield return (Child(path, key), value);
                }
            }
        }

        private static void Visit(string path, JsonNode? node, Action<string, string> visit)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (childPath, value) in Children(obj, path))
                    {
                        Visit(childPath, value, visit);
                    }

                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        Visit($"{path}[{i}]", array[i], visit);
                    }

                    break;
                case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                    visit(path, value.GetValue<string>());
                    break;
            }
        }

        private static void Compare(string path, JsonNode? stored, JsonNode? view, List<string> paths)
        {
            if (IsEmpty(stored)) return;
            if (IsEmpty(view))
            {
                paths.Add(path);
                return;
            }

            switch (stored)
            {
                case JsonObject storedObj when view is JsonObject viewObj:
                    var viewChildren = Children(viewObj, path).GroupBy(c => c.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
                    foreach (var (childPath, value) in Children(storedObj, path))
                    {
                        Compare(childPath, value, viewChildren.GetValueOrDefault(childPath), paths);
                    }

                    break;
                case JsonArray storedArray when view is JsonArray viewArray:
                    for (var i = 0; i < storedArray.Count; i++)
                    {
                        Compare($"{path}[{i}]", storedArray[i], i < viewArray.Count ? viewArray[i] : null, paths);
                    }

                    break;
            }
        }

        private static bool IsEmpty(JsonNode? node) => node switch
        {
            null => true,
            JsonObject obj => obj.Count == 0,
            JsonArray array => array.Count == 0,
            JsonValue value => value.GetValueKind() switch
            {
                JsonValueKind.Null => true,
                JsonValueKind.String => value.GetValue<string>().Length == 0,
                _ => false,
            },
            _ => false,
        };
    }
}
