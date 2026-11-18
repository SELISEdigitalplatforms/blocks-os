using System.Text.Json;

namespace CompatReplay;

public sealed record AllowlistEntry(string Area, string Method, string Template, string? Review = null);

public sealed record ExcludedEntry(string Area, string Method, string Template, string Reason);

/// <summary>A GET that is not a pure read (claims a request, writes an audit row, exchanges a token).</summary>
public sealed record DeniedGetEntry(string Area, string Template, string Reason);

/// <summary>A GET the write scan flags and a person read and found safe, with a one-line reason ("audit only" for audit rows).</summary>
public sealed record SafeGetEntry(string Area, string Template, string Reason);

/// <summary>
/// The reviewed lists (read-allowlist.json). A POST is a read only if it is in <c>reads</c>, each with a review note naming
/// the service method that was read; <c>excluded</c> records read-sounding POSTs found to write. GETs are reads unless
/// denied (name rules in the builder plus <c>deniedGets</c>); a GET the scan flags must be in <c>deniedGets</c> or
/// <c>getReviewedSafe</c>.
/// </summary>
public sealed class ReadAllowlist
{
    private HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _denied = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _safe = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<AllowlistEntry> Reads { get; private set; } = [];

    public IReadOnlyList<ExcludedEntry> Excluded { get; private set; } = [];

    public IReadOnlyList<DeniedGetEntry> DeniedGets { get; private set; } = [];

    public IReadOnlyList<SafeGetEntry> SafeGets { get; private set; } = [];

    public static ReadAllowlist Default { get; } = Load(Path.Combine(AppContext.BaseDirectory, "read-allowlist.json"));

    public static ReadAllowlist Parse(string json)
    {
        var file = JsonSerializer.Deserialize<File>(json, Corpus.Options) ?? new File();
        var list = new ReadAllowlist
        {
            Reads = file.Reads ?? [], Excluded = file.Excluded ?? [], DeniedGets = file.DeniedGets ?? [], SafeGets = file.GetReviewedSafe ?? [],
        };
        list._keys = new HashSet<string>(list.Reads.Select(r => Key(r.Area, r.Method, r.Template)), StringComparer.OrdinalIgnoreCase);
        list._denied = new HashSet<string>(list.DeniedGets.Select(r => Key(r.Area, "GET", r.Template)), StringComparer.OrdinalIgnoreCase);
        list._safe = new HashSet<string>(list.SafeGets.Select(r => Key(r.Area, "GET", r.Template)), StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public static ReadAllowlist Load(string path) => Parse(System.IO.File.ReadAllText(path));

    public bool Contains(string area, string method, string template) => _keys.Contains(Key(area, method, template));

    public bool IsDeniedGet(string area, string template) => _denied.Contains(Key(area, "GET", template));

    public bool IsSafeGet(string area, string template) => _safe.Contains(Key(area, "GET", template));

    private static string Key(string area, string method, string template) => $"{area} {method} {template}";

    private sealed class File
    {
        public List<AllowlistEntry>? Reads { get; set; }

        public List<ExcludedEntry>? Excluded { get; set; }

        public List<DeniedGetEntry>? DeniedGets { get; set; }

        public List<SafeGetEntry>? GetReviewedSafe { get; set; }
    }
}
