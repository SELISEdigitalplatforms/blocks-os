using System.Text.Json;
using System.Text.Json.Nodes;

namespace CompatReplay;

/// <summary>
/// One request of the corpus. <see cref="OldUrl"/> and <see cref="NewUrl"/> are paths (with query) relative to the
/// old and the new base URL. Headers hold no credentials: the tenant key and the bearer token come from environment
/// variables when the replay runs. <see cref="Mutates"/> marks requests that may change data; the replay sends them
/// only with <c>--include-mutating</c>, and then only at the compatibility tenant.
/// </summary>
public sealed record ReplayRequest(
    string Area,
    string Method,
    string OldUrl,
    string NewUrl,
    IReadOnlyDictionary<string, string> Headers,
    byte[]? Body,
    bool Mutates,
    IReadOnlyList<string>? Tags = null);

public static class Corpus
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static IReadOnlyList<ReplayRequest> Load(string path) =>
        JsonSerializer.Deserialize<List<ReplayRequest>>(File.ReadAllText(path), Options)
        ?? throw new InvalidDataException($"{path} is not a corpus file");

    public static void Save(string path, IReadOnlyList<ReplayRequest> requests) =>
        File.WriteAllText(path, JsonSerializer.Serialize(requests, Options) + "\n");
}

/// <summary>One endpoint of an area's snapshot (<c>server/tests/Api.Tests/Parity/snapshot/&lt;area&gt;.json</c>).</summary>
public sealed record SnapshotEntry(string Area, string Method, string Template, bool Anonymous, string Source);

/// <summary>How often a client called an endpoint, from the access logs (paths only).</summary>
public sealed record UsageEntry(string Client, string Area, string Method, string Template, int Count);

/// <summary>
/// Optional hand-written inputs for the corpus builder: route parameter values, request bodies (from the moved tests)
/// and mutation overrides. Keys of <c>bodies</c> and <c>mutates</c> are <c>"METHOD area template"</c>, for example
/// <c>"POST os api/Project/Create"</c>. Values in this file are fixtures for the compatibility tenant, never secrets.
/// </summary>
public sealed class CorpusFixtures
{
    public Dictionary<string, string> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, JsonNode?> Bodies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, bool> Mutates { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static CorpusFixtures None { get; } = new();

    public static CorpusFixtures Parse(string json)
    {
        var parsed = JsonSerializer.Deserialize<CorpusFixtures>(json, Corpus.Options) ?? new CorpusFixtures();
        return new CorpusFixtures
        {
            Params = new Dictionary<string, string>(parsed.Params, StringComparer.OrdinalIgnoreCase),
            Bodies = new Dictionary<string, JsonNode?>(parsed.Bodies, StringComparer.OrdinalIgnoreCase),
            Mutates = new Dictionary<string, bool>(parsed.Mutates, StringComparer.OrdinalIgnoreCase),
        };
    }

    public static CorpusFixtures Load(string path) => Parse(File.ReadAllText(path));
}

public sealed record UsageFile(IReadOnlyList<UsageEntry> Usage, IReadOnlyList<UnmatchedEntry> Unmatched)
{
    public static UsageFile Load(string path) =>
        JsonSerializer.Deserialize<UsageFile>(File.ReadAllText(path), Corpus.Options)
        ?? throw new InvalidDataException($"{path} is not a usage file");
}

public sealed record UnmatchedEntry(string Client, string Method, string Path, int Count);
