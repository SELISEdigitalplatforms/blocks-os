using System.Text.Json;

namespace CompatReplay;

public sealed record AllowlistEntry(string Area, string Method, string Template);

public sealed record ExcludedEntry(string Area, string Method, string Template, string Reason);

/// <summary>
/// The reviewed list of POST endpoints that only read (read-allowlist.json). A POST is a read only if it is listed; the
/// file also records the read-sounding POSTs that were reviewed and found to write, with the reason.
/// </summary>
public sealed class ReadAllowlist
{
    private HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<AllowlistEntry> Reads { get; private set; } = [];

    public IReadOnlyList<ExcludedEntry> Excluded { get; private set; } = [];

    public static ReadAllowlist Default { get; } = Load(Path.Combine(AppContext.BaseDirectory, "read-allowlist.json"));

    public static ReadAllowlist Parse(string json)
    {
        var file = JsonSerializer.Deserialize<File>(json, Corpus.Options) ?? new File();
        var list = new ReadAllowlist { Reads = file.Reads ?? [], Excluded = file.Excluded ?? [] };
        list._keys = new HashSet<string>(list.Reads.Select(r => Key(r.Area, r.Method, r.Template)), StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public static ReadAllowlist Load(string path) => Parse(System.IO.File.ReadAllText(path));

    public bool Contains(string area, string method, string template) => _keys.Contains(Key(area, method, template));

    private static string Key(string area, string method, string template) => $"{area} {method} {template}";

    private sealed class File
    {
        public List<AllowlistEntry>? Reads { get; set; }

        public List<ExcludedEntry>? Excluded { get; set; }
    }
}
