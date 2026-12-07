using System.Globalization;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;

namespace Workflow.DomainService.Transfer
{
    /// <summary>
    /// The v0 workflow file (spec #284 6.4): today's console export and blocks-cli's, a root <c>{ name, settings, nodes,
    /// edges }</c> without <c>format</c>. Read as one v1 item.
    /// </summary>
    public static class WorkflowLegacyReader
    {
        /// <summary>
        /// For <see cref="EnvelopeReadOptions.ReadLegacy"/>: one item with an empty description and no pinData, or null
        /// when the root is not a v0 file (a non-blank string <c>name</c>, arrays <c>nodes</c> and <c>edges</c>, an
        /// object <c>settings</c>; the test of <c>WorkflowImportMapper.Preflight</c>).
        /// </summary>
        public static IReadOnlyList<JsonObject>? Read(JsonNode root)
        {
            if (root is not JsonObject obj
                || obj.ContainsKey("format")
                || string.IsNullOrWhiteSpace(WorkflowTransferPaths.Text(obj["name"]))
                || obj["nodes"] is not JsonArray nodes
                || obj["edges"] is not JsonArray edges
                || obj["settings"] is not JsonObject settings)
            {
                return null;
            }

            var copiedNodes = new JsonArray();
            foreach (var node in nodes)
            {
                var copy = node?.DeepClone();
                if (copy is JsonObject nodeObj) nodeObj.Remove("pinData");
                copiedNodes.Add(copy);
            }

            return
            [
                new JsonObject
                {
                    ["name"] = WorkflowTransferPaths.Text(obj["name"]),
                    ["description"] = string.Empty,
                    ["settings"] = settings.DeepClone(),
                    ["nodes"] = copiedNodes,
                    ["edges"] = edges.DeepClone(),
                },
            ];
        }

        /// <summary>
        /// The masked values of a legacy file, which carries no list of them: every string value S1 sees as masked
        /// (<c>__REDACTED__</c> or <c>***</c>), as <c>masked</c> entries with its path.
        /// </summary>
        public static IReadOnlyList<MaskedValue> MaskedValues(IReadOnlyList<JsonObject> items, IDataTransferHelper helper)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(helper);
            var masked = new List<MaskedValue>();
            for (var i = 0; i < items.Count; i++)
            {
                var key = i.ToString(CultureInfo.InvariantCulture);
                WorkflowTransferPaths.ForEachString(items[i], (path, value) =>
                {
                    if (helper.IsMasked(value)) masked.Add(new MaskedValue { ItemKey = key, Field = path, Kind = MaskedValue.KindMasked });
                });
            }

            return masked;
        }

        /// <summary>A v1 item as the file has it, without unknown item properties.</summary>
        public static JsonObject KnownProperties(JsonObject item)
        {
            ArgumentNullException.ThrowIfNull(item);
            var known = new JsonObject();
            foreach (var name in _itemProperties)
            {
                if (item.TryGetPropertyValue(name, out var value)) known[name] = value?.DeepClone();
            }

            return known;
        }

        private static readonly string[] _itemProperties =
            ["sourceId", "name", "description", "organizationId", "tags", "language", "settings", "nodes", "edges"];
    }
}
