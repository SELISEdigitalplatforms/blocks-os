using System.Globalization;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Utils;

namespace Workflow.DomainService.Transfer
{
    /// <summary>
    /// The workflow export job (spec #284 6.3, job part), run by S2 in the requester's context, so every read is held to
    /// the requester's policies. Writes one envelope file to <see cref="TransferExportContext.Output"/> only when every
    /// check passed; any failure throws, and S2 keeps no file. Stored values are compared by path only and never written.
    /// </summary>
    public sealed class WorkflowExportHandler : ITransferExportHandler
    {
        /// <summary>Left out of each item's hash: where it came from, not what it is.</summary>
        private static readonly string[] HashIgnore = ["sourceId"];

        private readonly IWorkflowRepository _workflows;
        private readonly IDataTransferHelper _helper;
        private readonly TimeProvider _time;

        public WorkflowExportHandler(IWorkflowRepository workflows, IDataTransferHelper helper, TimeProvider time)
        {
            _workflows = workflows;
            _helper = helper;
            _time = time;
        }

        public string Area => TransferAreas.Workflow;

        public async Task<TransferExportOutcome> RunAsync(TransferExportContext context, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(context);
            var tenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty;
            var ids = await ResolveIdsAsync(tenantId, context.Parameters).ConfigureAwait(false);

            var items = new List<JsonObject>(ids.Count);
            var masked = new List<MaskedValue>();
            var secretNames = new List<string>();
            foreach (var id in ids)
            {
                ct.ThrowIfCancellationRequested();
                var view = await _workflows.GetWorkflowForViewAsync(tenantId, id).ConfigureAwait(false);
                var stored = await _workflows.GetWorkflowAsync(tenantId, id).ConfigureAwait(false);
                if (view is null || stored is null) throw WorkflowExportService.NotFound([id]);

                var itemKey = items.Count.ToString(CultureInfo.InvariantCulture);
                var item = ToItem(view);
                masked.AddRange(WorkflowTransferPaths.Cleared(ToItem(stored), item)
                    .Select(path => new MaskedValue { ItemKey = itemKey, Field = path, Kind = MaskedValue.KindCleared }));
                masked.AddRange(MaskCredentials(item, _helper)
                    .Select(path => new MaskedValue { ItemKey = itemKey, Field = path, Kind = MaskedValue.KindMasked }));
                foreach (var node in WorkflowImportFieldRules.Nodes(item))
                {
                    secretNames.AddRange(_helper.FindSecretNames(node.Parameters).Where(n => !secretNames.Contains(n, StringComparer.Ordinal)));
                }

                items.Add(item);
            }

            var source = await _helper.GetSourceAsync(ct).ConfigureAwait(false);
            var envelope = _helper.Wrap(WorkflowTransferFormat.Name, WorkflowTransferFormat.CurrentVersion, items, secretNames, masked, source, HashIgnore);
            var bytes = _helper.Serialize(envelope);
            await context.Output.WriteAsync(bytes, ct).ConfigureAwait(false);
            return new TransferExportOutcome(FileName(), WorkflowTransferFormat.ContentType, items.Count);
        }

        /// <summary>The stored ids, all visible; or every visible id for <c>all</c>. A stored id no longer visible fails the job.</summary>
        private async Task<IReadOnlyList<string>> ResolveIdsAsync(string tenantId, JsonObject parameters)
        {
            if (parameters?[WorkflowExportService.AllParameter] is JsonValue all && all.TryGetValue<bool>(out var isAll) && isAll)
            {
                return await _workflows.GetVisibleWorkflowIdsAsync(tenantId, null, null).ConfigureAwait(false);
            }

            var stored = (parameters?[WorkflowExportService.WorkflowIdsParameter] as JsonArray ?? [])
                .Select(WorkflowTransferPaths.Text).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            var visible = (await _workflows.GetVisibleWorkflowIdsAsync(tenantId, stored, null).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
            var missing = stored.Where(id => !visible.Contains(id)).ToList();
            if (missing.Count > 0) throw WorkflowExportService.NotFound(missing);
            return stored;
        }

        internal static JsonObject ToItem(WorkflowEntity workflow)
        {
            WorkflowProcessor.Sanitize(workflow);
            return WorkflowTransferItem.From(workflow).ToJson();
        }

        /// <summary>
        /// Masks literal credentials in the item (S1 Secrets): values under sensitive keys in header and query maps and in
        /// JSON bodies, and URL credentials. <c>{{$VAR.name}}</c> values are kept. Returns the masked paths.
        /// </summary>
        /// <summary>Masks literal credentials in the item as the export does and answers the masked paths.</summary>
        internal static List<string> MaskCredentials(JsonObject item, IDataTransferHelper helper)
        {
            var paths = new List<string>();
            foreach (var node in WorkflowImportFieldRules.Nodes(item))
            {
                foreach (var (key, value) in node.Parameters.ToList())
                {
                    var path = WorkflowTransferPaths.Parameter(node.Id, key);
                    switch (value)
                    {
                        case JsonObject map when WorkflowImportFieldRules.MapKeys.Contains(key):
                            foreach (var (entryKey, entryValue) in map.ToList())
                            {
                                MaskValue(map, entryKey, entryValue, WorkflowTransferPaths.Child(path, entryKey), paths, helper);
                            }

                            break;
                        case JsonObject or JsonArray when string.Equals(key, "body", StringComparison.OrdinalIgnoreCase):
                            MaskBody(value, path, paths, helper);
                            break;
                        case JsonValue when string.Equals(key, "url", StringComparison.OrdinalIgnoreCase) && WorkflowTransferPaths.Text(value) is { } url:
                            var shown = helper.MaskUrlCredentials(url, out var changed);
                            if (changed)
                            {
                                node.Parameters[key] = shown;
                                paths.Add(path);
                            }

                            break;
                    }
                }
            }

            return paths;
        }

        private static void MaskBody(JsonNode? node, string path, List<string> paths, IDataTransferHelper helper)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (key, value) in obj.ToList())
                    {
                        var childPath = WorkflowTransferPaths.Child(path, key);
                        if (value is JsonValue) MaskValue(obj, key, value, childPath, paths, helper);
                        else MaskBody(value, childPath, paths, helper);
                    }

                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        // A form or multipart row: the key is the field name, only the value can be a credential.
                        if (array[i] is JsonObject row && WorkflowImportFieldRules.FormFieldName(row) is { } fieldName)
                        {
                            var valuePath = WorkflowTransferPaths.Child($"{path}[{i}]", WorkflowImportFieldRules.FormValueKey);
                            MaskValue(row, WorkflowImportFieldRules.FormValueKey, row[WorkflowImportFieldRules.FormValueKey], valuePath, paths, helper, fieldName);
                        }
                        else
                        {
                            MaskBody(array[i], $"{path}[{i}]", paths, helper);
                        }
                    }

                    break;
            }
        }

        /// <summary>Masks <paramref name="key"/>'s value, judged by <paramref name="name"/> (default: the key itself).</summary>
        private static void MaskValue(JsonObject parent, string key, JsonNode? value, string path, List<string> paths, IDataTransferHelper helper, string? name = null)
        {
            var text = WorkflowTransferPaths.Text(value);
            if (text is null) return;
            var shown = helper.MaskValue(name ?? key, text);
            if (string.Equals(shown, text, StringComparison.Ordinal)) return;
            parent[key] = shown;
            paths.Add(path);
        }

        /// <summary><c>workflow_export_{yyyyMMddHHmmss}.json</c> (UTC), as the schema export names its file.</summary>
        private string FileName() =>
            $"workflow_export_{_time.GetUtcNow().UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}.json";
    }
}
