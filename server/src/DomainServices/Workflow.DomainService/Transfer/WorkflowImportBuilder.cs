using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Blocks.Genesis.Entities.Logic;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using Workflow.DomainService.Import;
using Workflow.DomainService.Utils;

namespace Workflow.DomainService.Transfer
{
    /// <summary>
    /// Builds the workflow an import saves from one file item (spec #284 6.6, revision 6.12). Shared by the preview, which
    /// compares it with the workflow already there, and the import job, which saves it, so both see the same result.
    /// A created workflow gets new step ids. An update keeps the file's step ids: an update only happens when the file was
    /// exported from this same workflow, so they are the workflow's own ids and its webhook URLs stay the same.
    /// </summary>
    internal static class WorkflowImportBuilder
    {
        // Carried through the mapper on each step's settings to tell which file step a mapped step came from. Its value
        // holds only letters, so the mapper's id replacement (any substring equal to a step id) never touches it.
        private const string _stepKey = "__importStep";

        /// <summary>The entity of one row: the given id, the target tenant, the import's clears, unpublished.</summary>
        public static WorkflowEntity Build(JsonObject item, string workflowId, WorkflowSettings settings, string tenantId, string userId, DateTime now, bool keepStepIds)
        {
            var remapped = (keepStepIds ? RemapKeepingIds(item) : WorkflowImportFieldRules.Remap(PinDataRemoved(item))) ?? throw new InvalidOperationException("The item has no importable nodes.");
            foreach (var node in remapped.Nodes)
            {
                Clear(node);
            }

            WorkflowImportMapper.RewriteProjectIdentity(remapped.Nodes, tenantId);
            var workflow = new WorkflowEntity
            {
                ItemId = workflowId,
                TenantId = tenantId,
                Name = WorkflowTransferPaths.Text(item["name"]) ?? string.Empty,
                Description = WorkflowTransferPaths.Text(item["description"]) ?? string.Empty,
                OrganizationId = WorkflowTransferPaths.Text(item["organizationId"]) is { Length: > 0 } organization ? organization : "default",
                Tags = (item["tags"] as JsonArray ?? []).Select(WorkflowTransferPaths.Text).OfType<string>().ToList(),
                Language = WorkflowTransferPaths.Text(item["language"]),
                Nodes = remapped.Nodes,
                Edges = remapped.Edges,
                Settings = settings,
                IsDirty = true,
                IsPublished = false,
                PublishedVersionId = null,
                LastPublishedVersionId = null,
                PublishedMeta = null,
                TestMeta = null,
                CreatedDate = now,
                LastUpdatedDate = now,
                CreatedBy = userId,
                LastUpdatedBy = userId,
            };
            WorkflowProcessor.Sanitize(workflow);
            return workflow;
        }

        /// <summary>
        /// The mapper's result (valid steps and connections only) with each step's file id put back, and every reference
        /// to it rewritten the same way.
        /// </summary>
        public static RemappedWorkflow? RemapKeepingIds(JsonObject item)
        {
            ArgumentNullException.ThrowIfNull(item);
            var copy = PinDataRemoved(item);
            var fileIds = new List<string?>();
            if (copy["nodes"] is JsonArray nodes)
            {
                for (var i = 0; i < nodes.Count; i++)
                {
                    fileIds.Add(nodes[i] is JsonObject n ? WorkflowTransferPaths.Text(n["id"]) : null);
                    if (nodes[i] is not JsonObject node) continue;
                    if (node["settings"] is not JsonObject settings)
                    {
                        settings = [];
                        node["settings"] = settings;
                    }

                    settings[_stepKey] = Encode(i);
                }
            }

            var remapped = WorkflowImportFieldRules.Remap(copy);
            if (remapped is null) return null;

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var node in remapped.Nodes)
            {
                var index = node.Settings is { } s && s.TryGetValue(_stepKey, out var value) && value.IsString ? Decode(value.AsString) : -1;
                node.Settings?.Remove(_stepKey);
                if (index < 0 || index >= fileIds.Count || fileIds[index] is not { Length: > 0 } fileId) continue;
                map[node.Id] = fileId;
            }

            foreach (var node in remapped.Nodes)
            {
                if (map.TryGetValue(node.Id, out var stable)) node.Id = stable;
                node.Parameters = Rewrite(node.Parameters, map);
                node.Settings = Rewrite(node.Settings, map);
            }

            foreach (var edge in remapped.Edges)
            {
                edge.Id = WorkflowImportMapper.ReplaceIdsInString(edge.Id ?? string.Empty, map);
                edge.Source = WorkflowImportMapper.ReplaceIdsInString(edge.Source ?? string.Empty, map);
                edge.Target = WorkflowImportMapper.ReplaceIdsInString(edge.Target ?? string.Empty, map);
                if (edge.SourceHandle is not null) edge.SourceHandle = WorkflowImportMapper.ReplaceIdsInString(edge.SourceHandle, map);
                if (edge.TargetHandle is not null) edge.TargetHandle = WorkflowImportMapper.ReplaceIdsInString(edge.TargetHandle, map);
            }

            return remapped;
        }

        private static JsonObject PinDataRemoved(JsonObject item)
        {
            var copy = (JsonObject)item.DeepClone();
            foreach (var node in (copy["nodes"] as JsonArray ?? []).OfType<JsonObject>()) node.Remove("pinData");
            return copy;
        }

        /// <summary>The values the import always clears (email mailbox, agent) or drops (schedule item id).</summary>
        public static void Clear(NodeEntity node)
        {
            node.Parameters ??= new BsonDocument();
            var (_, keys) = WorkflowImportFieldRules.ClearedKeys(node.Type ?? string.Empty);
            foreach (var name in node.Parameters.Names.Where(n => keys.Any(k => string.Equals(n, k, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                node.Parameters[name] = string.Empty;
            }

            foreach (var name in node.Parameters.Names.Where(n => string.Equals(n, "scheduleItemId", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                node.Parameters.Remove(name);
            }
        }

        /// <summary>The alert settings of a file item, kept as they are (the job's alert rule is applied by the caller).</summary>
        public static WorkflowAlertMode Mode(JsonNode? mode) => mode switch
        {
            JsonValue value when value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<int>(out var number) && Enum.IsDefined(typeof(WorkflowAlertMode), number) => (WorkflowAlertMode)number,
            JsonValue value when Enum.TryParse<WorkflowAlertMode>(WorkflowTransferPaths.Text(value), ignoreCase: true, out var named) && Enum.IsDefined(named) => named,
            _ => WorkflowAlertMode.Workflow,
        };

        /// <summary>Both webhook URL shapes (D27) for each webhook trigger node of the workflow.</summary>
        public static List<ImportWebhookUrl>? WebhookUrls(WorkflowEntity workflow, string tenantId)
        {
            var urls = workflow.Nodes
                .Where(n => n.Type == LogicConstants.WebhookTriggerNodeType && n.Category == LogicConstants.TriggerCategory)
                .SelectMany(n => new[]
                {
                    new ImportWebhookUrl { NodeId = n.Id, Kind = ImportWebhookUrl.KindTenantInPath, Url = $"/api/Workflow/Webhook/{tenantId}/{workflow.ItemId}/{n.Id}" },
                    new ImportWebhookUrl { NodeId = n.Id, Kind = ImportWebhookUrl.KindTenantFromHeader, Url = $"/api/Workflow/Webhook/{workflow.ItemId}/{n.Id}" },
                })
                .ToList();
            return urls.Count == 0 ? null : urls;
        }

        private static BsonDocument Rewrite(BsonDocument? document, Dictionary<string, string> map)
        {
            if (document is null) return new BsonDocument();
            if (map.Count == 0 || document.ElementCount == 0) return document;
            var json = document.ToJson(new JsonWriterSettings { OutputMode = JsonOutputMode.CanonicalExtendedJson });
            var rewritten = WorkflowImportMapper.ReplaceIdsInString(json, map);
            return ReferenceEquals(json, rewritten) || json == rewritten ? document : BsonDocument.Parse(rewritten);
        }

        // Index 12 → "bc": letters only, so no step id can be a part of it.
        private static string Encode(int index) =>
            string.Concat(index.ToString(CultureInfo.InvariantCulture).Select(c => (char)('a' + (c - '0'))));

        private static int Decode(string text)
        {
            if (text.Length == 0 || text.Any(c => c is < 'a' or > 'j')) return -1;
            return int.TryParse(string.Concat(text.Select(c => (char)('0' + (c - 'a')))), NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1;
        }
    }
}
