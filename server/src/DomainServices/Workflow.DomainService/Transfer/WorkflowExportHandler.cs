using System.Globalization;
using System.Text;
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
            var max = _helper.Limits.MaxImportItems;
            var ids = await ResolveIdsAsync(tenantId, context.Parameters).ConfigureAwait(false);
            if (ids.Count > max) throw WorkflowExportService.TooMany(ids.Count, max);

            var items = new List<JsonObject>(ids.Count);
            var masked = new List<MaskedValue>();
            var secretNames = new List<string>();
            string? firstName = null;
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
                masked.AddRange(MaskCredentials(item)
                    .Select(path => new MaskedValue { ItemKey = itemKey, Field = path, Kind = MaskedValue.KindMasked }));
                foreach (var node in WorkflowImportFieldRules.Nodes(item))
                {
                    secretNames.AddRange(_helper.FindSecretNames(node.Parameters).Where(n => !secretNames.Contains(n, StringComparer.Ordinal)));
                }

                firstName ??= view.Name;
                items.Add(item);
            }

            var source = await _helper.GetSourceAsync(ct).ConfigureAwait(false);
            var envelope = _helper.Wrap(WorkflowTransferFormat.Name, WorkflowTransferFormat.CurrentVersion, items, secretNames, masked, source);
            var bytes = _helper.Serialize(envelope);
            await context.Output.WriteAsync(bytes, ct).ConfigureAwait(false);
            return new TransferExportOutcome(FileName(items.Count == 1 ? firstName : null), WorkflowTransferFormat.ContentType, items.Count);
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

        private static JsonObject ToItem(WorkflowEntity workflow)
        {
            WorkflowProcessor.Sanitize(workflow);
            return WorkflowTransferItem.From(workflow).ToJson();
        }

        /// <summary>
        /// Masks literal credentials in the item (S1 Secrets): values under sensitive keys in header and query maps and in
        /// JSON bodies, and URL credentials. <c>{{$VAR.name}}</c> values are kept. Returns the masked paths.
        /// </summary>
        private List<string> MaskCredentials(JsonObject item)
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
                                MaskValue(map, entryKey, entryValue, WorkflowTransferPaths.Child(path, entryKey), paths);
                            }

                            break;
                        case JsonObject or JsonArray when string.Equals(key, "body", StringComparison.OrdinalIgnoreCase):
                            MaskBody(value, path, paths);
                            break;
                        case JsonValue when string.Equals(key, "url", StringComparison.OrdinalIgnoreCase) && WorkflowTransferPaths.Text(value) is { } url:
                            var shown = _helper.MaskUrlCredentials(url, out var changed);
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

        private void MaskBody(JsonNode? node, string path, List<string> paths)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (key, value) in obj.ToList())
                    {
                        var childPath = WorkflowTransferPaths.Child(path, key);
                        if (value is JsonValue) MaskValue(obj, key, value, childPath, paths);
                        else MaskBody(value, childPath, paths);
                    }

                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        MaskBody(array[i], $"{path}[{i}]", paths);
                    }

                    break;
            }
        }

        private void MaskValue(JsonObject parent, string key, JsonNode? value, string path, List<string> paths)
        {
            var text = WorkflowTransferPaths.Text(value);
            if (text is null) return;
            var shown = _helper.MaskValue(key, text);
            if (string.Equals(shown, text, StringComparison.Ordinal)) return;
            parent[key] = shown;
            paths.Add(path);
        }

        /// <summary><c>{slug(name)}-{yyyy-MM-dd}.json</c> for one workflow, <c>workflows-{yyyy-MM-dd}.json</c> for more (UTC).</summary>
        private string FileName(string? singleName)
        {
            var date = _time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (singleName is null) return $"workflows-{date}.json";
            var slug = Slug(singleName);
            return $"{(slug.Length == 0 ? "workflow" : slug)}-{date}.json";
        }

        /// <summary>Lower case; runs of anything but a-z and 0-9 become one <c>-</c>; no leading or trailing <c>-</c>.</summary>
        internal static string Slug(string name)
        {
            var builder = new StringBuilder();
            foreach (var c in name)
            {
                if (c is >= 'A' and <= 'Z') builder.Append((char)(c + ('a' - 'A')));
                else if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9')) builder.Append(c);
                else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
            }

            return builder.ToString().TrimEnd('-');
        }
    }
}
