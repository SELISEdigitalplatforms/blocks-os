using System.Text;
using System.Text.Json.Nodes;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models.Import;

namespace DataGateway.DomainService.Services;

/// <summary>
/// The preview's compare JSON (#131): per changed row, the whole compared state of each side, the same state the
/// fingerprint hashes, as compact canonical JSON. Built only by <see cref="SchemaImportAnalysis.ToPreview()"/>, from
/// copies of the analyzer's nodes, and bounded: each side at most <see cref="SideMaxBytes"/> and the included sides of
/// one preview at most <see cref="TotalMaxBytes"/> (UTF-8 bytes, caps inclusive). A row over a cap gets neither side.
/// </summary>
public static class SchemaImportCompareJson
{
    public const int SideMaxBytes = 1_048_576;

    public const int TotalMaxBytes = SchemaImportFileReader.MaxFileBytes;

    /// <summary>
    /// One step of the budget, in file order: a row with a side over <see cref="SideMaxBytes"/> is left out and uses
    /// nothing; otherwise it is included when the pair still fits <see cref="TotalMaxBytes"/>, and adds to <paramref name="used"/>.
    /// </summary>
    private static bool TryInclude(long currentBytes, long incomingBytes, ref long used)
    {
        if (currentBytes > SideMaxBytes || incomingBytes > SideMaxBytes)
            return false;
        if (used + currentBytes + incomingBytes > TotalMaxBytes)
            return false;
        used += currentBytes + incomingBytes;
        return true;
    }

    /// <summary>The budget over the changed rows' side sizes in file order: which rows are included, and the bytes used.</summary>
    public static (bool[] Included, SchemaImportCompareJsonSummary Summary) Plan(IReadOnlyList<(long CurrentBytes, long IncomingBytes)> sizes)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        long used = 0;
        var included = new bool[sizes.Count];
        for (var i = 0; i < sizes.Count; i++)
            included[i] = TryInclude(sizes[i].CurrentBytes, sizes[i].IncomingBytes, ref used);
        var count = included.Count(i => i);
        return (included, new SchemaImportCompareJsonSummary(count, sizes.Count - count, used));
    }

    /// <summary>Sets the compare JSON of the changed rows (preview row with its analysis row, in file order) under the budget.</summary>
    internal static SchemaImportCompareJsonSummary Fill(IEnumerable<(SchemaImportPreviewRow Preview, SchemaImportAnalysisRow Row)> changedRows)
    {
        var sides = changedRows.Select(p => (p.Preview, Current: Side(p.Row.CurrentCompared), Incoming: Side(p.Row.IncomingCompared))).ToList();
        var (included, summary) = Plan(sides.Select(s => ((long)Encoding.UTF8.GetByteCount(s.Current), (long)Encoding.UTF8.GetByteCount(s.Incoming))).ToList());
        for (var i = 0; i < sides.Count; i++)
        {
            var (preview, current, incoming) = sides[i];
            if (included[i])
            {
                preview.CurrentJson = current;
                preview.IncomingJson = incoming;
            }
            else
            {
                preview.CompareJsonOmitted = true;
            }
        }

        return summary;
    }

    /// <summary>
    /// One side: <c>{"schema", "policies"?, "validations"?, "indexes"?}</c>; an out-of-scope part is absent. Policies and
    /// validations are key/value entries (a key may occur twice); indexes carry their compared key only, not the name.
    /// </summary>
    internal static string Side(SchemaImportComparedState state)
    {
        var root = new JsonObject { ["schema"] = state.Schema?.DeepClone() };
        if (state.Policies is not null)
            root["policies"] = Entries(state.Policies);
        if (state.Validations is not null)
            root["validations"] = Entries(state.Validations);
        if (state.Indexes is not null)
            root["indexes"] = new JsonArray(Sorted(state.Indexes).Select(i => (JsonNode)IndexNode(i.Key)).ToArray());
        return SchemaExchangeCodec.Canonicalize(root);
    }

    /// <summary>Items in the order the part hash uses: by key, then by canonical value.</summary>
    private static IEnumerable<SchemaImportAnalyzer.Item> Sorted(IEnumerable<SchemaImportAnalyzer.Item> items) =>
        items.OrderBy(i => i.Key, StringComparer.Ordinal).ThenBy(i => i.Canonical, StringComparer.Ordinal);

    private static JsonArray Entries(IEnumerable<SchemaImportAnalyzer.Item> items) =>
        new(Sorted(items).Select(i => (JsonNode)new JsonObject { ["key"] = i.Key, ["value"] = JsonNode.Parse(i.Canonical) }).ToArray());

    /// <summary>The compared index key <c>{fields:[[name,direction]], unique}</c> in the change list's readable field shape.</summary>
    private static JsonObject IndexNode(string key)
    {
        var parsed = JsonNode.Parse(key)!.AsObject();
        var fields = parsed["fields"]!.AsArray()
            .Select(f => (JsonNode)new JsonObject { ["fieldName"] = f![0]!.GetValue<string>(), ["direction"] = f[1]!.GetValue<int>() })
            .ToArray();
        return new JsonObject { ["fields"] = new JsonArray(fields), ["isUnique"] = parsed["unique"]!.GetValue<bool>() };
    }
}

/// <summary>What one preview's compare JSON budget did: rows included, rows left out by a cap, and the UTF-8 bytes used.</summary>
public readonly record struct SchemaImportCompareJsonSummary(int Included, int Omitted, long UsedBytes);

/// <summary>One side's compared state as the analyzer built it: the schema node and the in-scope parts' items (null when out of scope).</summary>
internal sealed class SchemaImportComparedState
{
    public JsonObject? Schema { get; set; }
    public List<SchemaImportAnalyzer.Item>? Policies { get; set; }
    public List<SchemaImportAnalyzer.Item>? Validations { get; set; }
    public List<SchemaImportAnalyzer.Item>? Indexes { get; set; }
}
