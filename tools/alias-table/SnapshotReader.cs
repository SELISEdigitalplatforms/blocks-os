using System.Text.Json;

namespace AliasTable;

/// <summary>Reads the five <c>&lt;area&gt;.json</c> files of the parity snapshot (<c>server/tests/Api.Tests/Parity/snapshot</c>).</summary>
public static class SnapshotReader
{
    public static readonly IReadOnlyList<string> Areas = ["os", "data", "logic", "localization", "monitor"];

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<SnapshotEndpoint> ReadDirectory(string dir)
    {
        ArgumentException.ThrowIfNullOrEmpty(dir);
        var all = new List<SnapshotEndpoint>();
        foreach (var area in Areas)
        {
            var file = Path.Combine(dir, area + ".json");
            if (!File.Exists(file))
            {
                throw new AliasTableException($"Snapshot file '{file}' not found; pass the parity snapshot folder (server/tests/Api.Tests/Parity/snapshot).");
            }

            var rows = JsonSerializer.Deserialize<List<Row>>(File.ReadAllText(file), _json)
                ?? throw new AliasTableException($"Snapshot file '{file}' is empty.");
            all.AddRange(rows.Select(r => new SnapshotEndpoint(r.Area ?? area, r.Method ?? string.Empty, r.Template ?? string.Empty, r.Anonymous, r.Source ?? string.Empty)));
        }

        return all;
    }

    private sealed record Row(string? Area, string? Method, string? Template, bool Anonymous, string? Source);
}
