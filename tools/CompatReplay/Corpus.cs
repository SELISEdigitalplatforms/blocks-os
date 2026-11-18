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

    /// <summary>
    /// Loads a corpus. A credential header (Authorization, Cookie, x-blocks-key, Secret and the like) may only hold an
    /// environment placeholder such as <c>${COMPAT_COOKIE}</c>; a literal value fails the load, naming the row and the
    /// header but never the value.
    /// </summary>
    public static IReadOnlyList<ReplayRequest> Load(string path)
    {
        var requests = JsonSerializer.Deserialize<List<ReplayRequest>>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException($"{path} is not a corpus file");
        for (var i = 0; i < requests.Count; i++)
        {
            if (!IsRelativePath(requests[i].OldUrl) || !IsRelativePath(requests[i].NewUrl))
            {
                throw new InvalidDataException($"{path}: row {i} ({requests[i].Method}) has a URL that is not a relative path starting with a single slash; the base URLs come from the command line.");
            }

            if (requests[i].Mutates && requests[i].Tags?.Contains("no-tenant-key", StringComparer.OrdinalIgnoreCase) == true)
            {
                throw new InvalidDataException($"{path}: row {i} ({requests[i].Method} {requests[i].NewUrl}) is tagged no-tenant-key and mutates; writes always carry the compatibility tenant's key.");
            }

            foreach (var (name, value) in requests[i].Headers)
            {
                if (ReportWriter.IsSensitiveHeader(name) && !IsPlaceholder(value))
                {
                    throw new InvalidDataException($"{path}: row {i} ({requests[i].Method} {requests[i].NewUrl}) holds a literal {name} header; use an environment placeholder such as ${{NAME}}.");
                }
            }
        }

        return requests;
    }

    /// <summary>A path starting with a single slash: no scheme, no host, no backslash tricks, no control characters or whitespace. A query may hold anything.</summary>
    public static bool IsRelativePath(string url)
    {
        if (string.IsNullOrEmpty(url) || url[0] != '/' || (url.Length > 1 && (url[1] == '/' || url[1] == '\\')))
        {
            return false;
        }

        var cut = url.IndexOfAny(['?', '#']);
        var path = cut < 0 ? url : url[..cut];
        return !path.Contains("://", StringComparison.Ordinal) && !path.Contains('\\') && !path.Contains('@', StringComparison.Ordinal)
            && !path.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || ch == '\u007f');
    }

    public static bool IsPlaceholder(string value) => PlaceholderPattern.IsMatch(value);

    internal static readonly System.Text.RegularExpressions.Regex PlaceholderPattern = new(@"^\$\{([A-Za-z_][A-Za-z0-9_]*)\}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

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
