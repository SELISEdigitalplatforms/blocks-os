using System.Text.Json;
using System.Text.RegularExpressions;

namespace CompatReplay;

/// <summary>
/// One intentional difference (design 7.1, 7.4, 11.1). Every condition that is present must hold; absent ones match
/// anything. Regexes are case-insensitive. <c>pathRegex</c> is tested against the old and the new path (no query) and
/// holds if either matches. <c>oldStatus</c> and <c>newStatus</c> are tested against the two answers' status codes, so
/// the headers and body that go with an accepted status change are accepted too.
/// </summary>
public sealed class AcceptedEntry
{
    public string Id { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public List<string>? Areas { get; set; }

    public List<string>? Methods { get; set; }

    public string? PathRegex { get; set; }

    /// <summary>Request header name to a regex its value must match (the request must carry the header).</summary>
    public Dictionary<string, string>? RequestHeaders { get; set; }

    /// <summary>"status", "header", "body"; absent means every kind.</summary>
    public List<string>? Kinds { get; set; }

    /// <summary>Regex on the difference name (header name, JSON path).</summary>
    public string? NameRegex { get; set; }

    public string? OldStatus { get; set; }

    public string? NewStatus { get; set; }

    public string? OldValueRegex { get; set; }

    public string? NewValueRegex { get; set; }

    internal bool Matches(ReplayRequest request, CompareResult result, Difference difference)
    {
        if (Areas is { Count: > 0 } && !Areas.Contains(request.Area, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (Methods is { Count: > 0 } && !Methods.Contains(request.Method, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (Kinds is { Count: > 0 } && !Kinds.Contains(difference.Kind.ToString(), StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (PathRegex is not null && !new[] { request.OldUrl, request.NewUrl }.Any(u => Is(PathRegex, PathOf(u))))
        {
            return false;
        }

        if (RequestHeaders is not null && !RequestHeaders.All(h =>
                request.Headers.FirstOrDefault(r => r.Key.Equals(h.Key, StringComparison.OrdinalIgnoreCase)) is { Key: not null } found
                && Is(h.Value, found.Value)))
        {
            return false;
        }

        return (NameRegex is null || Is(NameRegex, difference.Name))
            && (OldStatus is null || Is(OldStatus, result.OldStatus.ToString()))
            && (NewStatus is null || Is(NewStatus, result.NewStatus.ToString()))
            && (OldValueRegex is null || (difference.OldValue is not null && Is(OldValueRegex, difference.OldValue)))
            && (NewValueRegex is null || (difference.NewValue is not null && Is(NewValueRegex, difference.NewValue)));
    }

    private static string PathOf(string url)
    {
        var cut = url.IndexOf('?', StringComparison.Ordinal);
        return cut < 0 ? url : url[..cut];
    }

    private static bool Is(string pattern, string value) =>
        Regex.IsMatch(value, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

public sealed class AcceptedDifferences
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public IReadOnlyList<AcceptedEntry> Entries { get; private set; } = [];

    public static AcceptedDifferences None { get; } = new();

    public static AcceptedDifferences Parse(string json)
    {
        var file = JsonSerializer.Deserialize<File>(json, Options) ?? new File();
        return new AcceptedDifferences { Entries = file.Accepted ?? [] };
    }

    public static AcceptedDifferences Load(string path) => Parse(System.IO.File.ReadAllText(path));

    /// <summary>The first accepted entry covering this difference of this request, or null when it is unexpected.</summary>
    public AcceptedEntry? Find(ReplayRequest request, CompareResult result, Difference difference) =>
        Entries.FirstOrDefault(e => e.Matches(request, result, difference));

    private sealed class File
    {
        public List<AcceptedEntry>? Accepted { get; set; }
    }
}
