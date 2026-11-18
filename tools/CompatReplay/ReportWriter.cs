using System.Text;
using System.Text.RegularExpressions;

namespace CompatReplay;

/// <summary>
/// Writes the markdown report. It holds method, path, status, compared header values and JSON paths, never request
/// headers or bodies. Values of credential headers and of query parameters that look like tokens are redacted, and
/// every secret read from the environment is scrubbed from the final text wherever it appears.
/// </summary>
public static partial class ReportWriter
{
    public const string Redacted = "[redacted]";

    private static readonly string[] SensitiveHeaders =
    [
        "authorization", "proxy-authorization", "cookie", "set-cookie", "x-blocks-key", "secret", "x-api-key", "x-auth-token",
    ];

    [GeneratedRegex(@"(?<=[?&])([^=&]*(?:token|key|secret|sig|signature|password|pwd|code|auth|credential)[^=&]*)=([^&]*)", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveQuery();

    public static bool IsSensitiveHeader(string name) =>
        SensitiveHeaders.Contains(name.Trim().ToLowerInvariant());

    public static string RedactUrl(string url) =>
        SensitiveQuery().Replace(url, m => $"{m.Groups[1].Value}={Redacted}");

    public static string FormatDifference(Difference d)
    {
        if (d.Kind == DifferenceKind.Header)
        {
            // Set-Cookie arrives from the comparer already reduced to names and attributes.
            if (d.Name is "Location" or "Link")
            {
                return $"header {d.Name}: {Show(d.OldValue is null ? null : RedactUrl(d.OldValue))} -> {Show(d.NewValue is null ? null : RedactUrl(d.NewValue))}";
            }

            return IsSensitiveHeader(d.Name) && !d.Name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)
                ? $"header {d.Name}: {Redacted} -> {Redacted}"
                : $"header {d.Name}: {Show(d.OldValue)} -> {Show(d.NewValue)}";
        }

        return d.Kind switch
        {
            DifferenceKind.Status => $"status: {d.OldValue} -> {d.NewValue}",
            DifferenceKind.Transport => $"no answer from the {d.Name} service ({d.OldValue})",
            _ => $"body: {d.Name} differs",
        };
    }

    private static string Show(string? value) => value is null ? "(absent)" : $"`{value}`";

    public static string Write(ReplayRun run, string title, IEnumerable<string> secrets)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {title}").AppendLine();
        sb.AppendLine($"- Old service: {Bases(run.Options.OldBases)}");
        sb.AppendLine($"- New service: {Bases(run.Options.NewBases)}");
        if (run.Options.IncludeMutating)
        {
            sb.AppendLine($"- Writes: sent, with the compatibility tenant's own key, tenant {run.Options.CompatTenantId}");
        }

        sb.AppendLine($"- Requests in corpus: {run.CorpusSize}");
        sb.AppendLine($"- Compared: {run.Outcomes.Count}");
        sb.AppendLine($"- Skipped (mutating): {run.SkippedMutating}");
        sb.AppendLine($"- Skipped (manual): {run.SkippedManual}");
        sb.AppendLine($"- Skipped (no base): {run.SkippedNoBase}");
        sb.AppendLine($"- Skipped (area filter): {run.SkippedArea}");
        sb.AppendLine($"- Equal: {run.EqualCount}");
        sb.AppendLine($"- Accepted differences: {run.AcceptedCount}");
        sb.AppendLine($"- Unexpected differences: {run.UnexpectedCount}").AppendLine();

        sb.AppendLine("## Unexpected differences").AppendLine();
        var unexpected = run.Outcomes.Where(o => o.Unexpected.Count > 0).ToList();
        if (unexpected.Count == 0)
        {
            sb.AppendLine("None.").AppendLine();
        }

        foreach (var outcome in unexpected)
        {
            sb.AppendLine($"### {Line(outcome.Request)}").AppendLine();
            foreach (var d in outcome.Unexpected)
            {
                sb.AppendLine($"- {FormatDifference(d)}");
            }

            sb.AppendLine();
        }

        sb.AppendLine("## Accepted differences").AppendLine();
        var hits = run.Outcomes.SelectMany(o => o.Accepted.Select(a => (o.Request, a))).ToList();
        if (hits.Count == 0)
        {
            sb.AppendLine("None.");
        }
        else
        {
            sb.AppendLine("| Id | Requests | Differences | Description |").AppendLine("|---|---|---|---|");
            foreach (var group in hits.GroupBy(h => h.a.Id).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var description = run.Options.Accepted.Entries.FirstOrDefault(e => e.Id == group.Key)?.Description ?? string.Empty;
                sb.AppendLine($"| {group.Key} | {group.Select(h => h.Request).Distinct().Count()} | {group.Count()} | {description} |");
            }
        }

        return Scrub(sb.ToString(), secrets);
    }

    private static string Line(ReplayRequest request)
    {
        var newUrl = RedactUrl(request.NewUrl);
        var oldUrl = RedactUrl(request.OldUrl);
        return oldUrl == newUrl ? $"{request.Method} {newUrl} ({request.Area})" : $"{request.Method} {newUrl} ({request.Area}; old {oldUrl})";
    }

    private static string Bases(IReadOnlyDictionary<string, Uri> bases) =>
        string.Join(", ", bases.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => bases.Count == 1 && b.Key == "*" ? HostOf(b.Value) : $"{b.Key}: {HostOf(b.Value)}"));

    private static string HostOf(Uri uri) => $"{uri.Scheme}://{uri.Authority.Split('@')[^1]}";

    /// <summary>Replaces every occurrence of each secret (four characters or more) with the redaction marker.</summary>
    public static string Scrub(string text, IEnumerable<string> secrets) =>
        secrets.Where(s => s.Length >= 4).OrderByDescending(s => s.Length)
            .Aggregate(text, (current, secret) => current.Replace(secret, Redacted, StringComparison.Ordinal));
}
