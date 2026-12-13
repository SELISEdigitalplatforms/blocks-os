using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.Genesis.Entities.Logic;
using Workflow.DomainService.Repositories;

namespace Workflow.DomainService.Transfer
{
    /// <summary>
    /// Finds the workflows a file updates (spec #284 revision 6.12). An item matches only when its <c>sourceId</c> is the id
    /// of a workflow the caller can see in this project, that is, when a project imports its own export (edited or not);
    /// any other item is created as a new workflow. Nothing is stored to remember a match. A matched row becomes
    /// <c>changed</c> or <c>same</c> by comparing the hash of the workflow here with the hash of the workflow the import would
    /// save, and gets the change list and both versions for the side-by-side compare.
    /// </summary>
    public sealed class WorkflowImportMatcher
    {
        /// <summary>The workflow area updates existing workflows (D35, D36).</summary>
        public const string Mode = ImportModes.CreateOrUpdate;

        // Larger workflows are compared by their change list only (the client shows no canvases).
        private const int _maxCompareBytes = 256 * 1024;

        private static readonly string[] _hashIgnore = ["sourceId"];
        private static readonly string[] _topLevel = ["name", "description", "organizationId", "tags", "language", "settings"];

        private readonly IWorkflowRepository _workflows;
        private readonly IDataTransferHelper _helper;
        private readonly TimeProvider _time;

        public WorkflowImportMatcher(IWorkflowRepository workflows, IDataTransferHelper helper, TimeProvider time)
        {
            _workflows = workflows;
            _helper = helper;
            _time = time;
        }

        /// <summary>Sets the match fields of every row whose item matches a visible workflow; other rows stay as they are.</summary>
        public async Task MatchAsync(IReadOnlyList<JsonObject> items, IReadOnlyList<PreviewRow> rows, IReadOnlySet<string> alertTargets, string tenantId, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(rows);
            var candidates = new Dictionary<int, string>();
            for (var i = 0; i < items.Count && i < rows.Count; i++)
            {
                if (rows[i].Status == PreviewRow.StatusBlocked) continue;
                if (WorkflowTransferPaths.Text(items[i]["sourceId"]) is { Length: > 0 } sourceId) candidates[i] = sourceId;
            }

            if (candidates.Count == 0) return;
            var visible = (await _workflows.GetVisibleWorkflowIdsAsync(tenantId, candidates.Values.Distinct(StringComparer.Ordinal).ToList(), null).ConfigureAwait(false))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var (index, id) in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (!visible.Contains(id)) continue;
                var view = await _workflows.GetWorkflowForViewAsync(tenantId, id).ConfigureAwait(false);
                if (view is null) continue;

                var current = WorkflowExportHandler.ToItem(view);
                WorkflowExportHandler.MaskCredentials(current, _helper);
                var incoming = Incoming(items[index], id, tenantId, alertTargets);
                var row = rows[index];
                row.TargetId = id;
                row.CurrentHash = _helper.ComputeHash(current, _hashIgnore);
                var same = incoming is not null && row.CurrentHash == _helper.ComputeHash(incoming, _hashIgnore);
                row.Status = same ? PreviewRow.StatusSame : PreviewRow.StatusChanged;
                row.Changes = incoming is null ? [] : Changes(current, incoming);
                if (incoming is not null && Fits(current) && Fits(incoming))
                {
                    row.Current = current;
                    row.Incoming = incoming;
                }
            }
        }

        /// <summary>The hash of the workflow as it is now, for the job's check that it did not change since the preview.</summary>
        public async Task<string?> CurrentHashAsync(string tenantId, string workflowId)
        {
            var view = await _workflows.GetWorkflowForViewAsync(tenantId, workflowId).ConfigureAwait(false);
            if (view is null) return null;
            var current = WorkflowExportHandler.ToItem(view);
            WorkflowExportHandler.MaskCredentials(current, _helper);
            return _helper.ComputeHash(current, _hashIgnore);
        }

        /// <summary>
        /// What an update changes, in the file's path notation: top-level fields, then per step id the whole step (added or
        /// removed) or its name, position, version, settings and each parameter, then per connection the whole connection.
        /// </summary>
        public static IReadOnlyList<FieldChange> Changes(JsonObject current, JsonObject incoming)
        {
            ArgumentNullException.ThrowIfNull(current);
            ArgumentNullException.ThrowIfNull(incoming);
            var changes = new List<FieldChange>();
            foreach (var field in _topLevel)
            {
                Add(changes, field, current[field], incoming[field]);
            }

            var before = ById(current["nodes"]);
            var after = ById(incoming["nodes"]);
            foreach (var id in before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal))
            {
                var path = $"{WorkflowTransferPaths.Nodes}[{id}]";
                before.TryGetValue(id, out var a);
                after.TryGetValue(id, out var b);
                if (a is null || b is null)
                {
                    Add(changes, path, a, b);
                    continue;
                }

                foreach (var field in new[] { "name", "position", "version", "settings" })
                {
                    Add(changes, $"{path}.{field}", a[field], b[field]);
                }

                var pa = a[WorkflowTransferPaths.Parameters] as JsonObject ?? [];
                var pb = b[WorkflowTransferPaths.Parameters] as JsonObject ?? [];
                foreach (var key in pa.Select(p => p.Key).Concat(pb.Select(p => p.Key)).Distinct(StringComparer.Ordinal))
                {
                    Add(changes, WorkflowTransferPaths.Parameter(id, key), pa[key], pb[key]);
                }
            }

            var edgesBefore = EdgesByKey(current["edges"]);
            var edgesAfter = EdgesByKey(incoming["edges"]);
            foreach (var key in edgesBefore.Keys.Concat(edgesAfter.Keys).Distinct(StringComparer.Ordinal))
            {
                edgesBefore.TryGetValue(key, out var a);
                edgesAfter.TryGetValue(key, out var b);
                if (a is null || b is null) Add(changes, $"edges[{key}]", a, b);
            }

            return changes;
        }

        private JsonObject? Incoming(JsonObject item, string workflowId, string tenantId, IReadOnlySet<string> alertTargets)
        {
            try
            {
                var settings = WorkflowImportApplyHandler.Settings(item, [], new Dictionary<string, int>(StringComparer.Ordinal), [], alertTargets);
                var built = WorkflowImportBuilder.Build(item, workflowId, settings, tenantId, "preview", _time.GetUtcNow().UtcDateTime, keepStepIds: true);
                var incoming = WorkflowExportHandler.ToItem(built);
                WorkflowExportHandler.MaskCredentials(incoming, _helper);
                return incoming;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private static Dictionary<string, JsonObject> ById(JsonNode? nodes)
        {
            var map = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var node in (nodes as JsonArray ?? []).OfType<JsonObject>())
            {
                if (WorkflowTransferPaths.Text(node["id"]) is { Length: > 0 } id) map.TryAdd(id, node);
            }

            return map;
        }

        // A connection is the same connection when it joins the same steps through the same handles.
        private static Dictionary<string, JsonObject> EdgesByKey(JsonNode? edges)
        {
            var map = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var edge in (edges as JsonArray ?? []).OfType<JsonObject>())
            {
                var key = string.Join("->",
                    WorkflowTransferPaths.Text(edge["source"]), WorkflowTransferPaths.Text(edge["sourceHandle"]),
                    WorkflowTransferPaths.Text(edge["target"]), WorkflowTransferPaths.Text(edge["targetHandle"]));
                map.TryAdd(key, edge);
            }

            return map;
        }

        private static void Add(List<FieldChange> changes, string field, JsonNode? mine, JsonNode? incoming)
        {
            if (JsonNode.DeepEquals(Normal(mine), Normal(incoming))) return;
            changes.Add(new FieldChange { Field = field, Mine = mine?.DeepClone(), Incoming = incoming?.DeepClone() });
        }

        // Null, an empty text, an empty list and an empty object all mean "not set".
        private static JsonNode? Normal(JsonNode? node) => node switch
        {
            JsonArray { Count: 0 } or JsonObject { Count: 0 } => null,
            JsonValue value when WorkflowTransferPaths.Text(value) is "" => null,
            _ => node,
        };

        private static bool Fits(JsonObject item) => item.ToJsonString().Length <= _maxCompareBytes;
    }
}
