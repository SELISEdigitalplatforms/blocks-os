using System.Text.Json;

namespace CompatReplay;

/// <summary>
/// Command line. Replay (default): <c>--corpus f --old-base url --new-base url --tenant-key-env VAR [--bearer-env VAR]
/// --report f [--include-mutating] [--rules f] [--accepted f] [--title t] [--timeout-seconds n]</c>. Exit 0 when every
/// difference is accepted, 1 on any other difference, 2 on a usage error. Subcommands: <c>build-corpus</c>,
/// <c>import-logs</c>. Credentials are read from the environment variables named on the command line and are never
/// written anywhere.
/// </summary>
public static class Cli
{
    private static readonly string[] Flags = ["--include-mutating", "--skip-scan"];

    public static async Task<int> RunAsync(string[] args, Func<string, string?> getEnv, TextWriter stdout, TextWriter stderr, HttpMessageHandler? handler = null)
    {
        try
        {
            if (args.Length > 0 && args[0] == "build-corpus")
            {
                return BuildCorpus(Parse(args.Skip(1)), stdout, stderr);
            }

            if (args.Length > 0 && args[0] == "import-logs")
            {
                return ImportLogs(Parse(args.Skip(1)), stdout);
            }

            return await ReplayAsync(Parse(args), getEnv, stdout, handler).ConfigureAwait(false);
        }
        catch (UsageException e)
        {
            await stderr.WriteLineAsync(e.Message).ConfigureAwait(false);
            await stderr.WriteLineAsync("Usage: CompatReplay --corpus <file> --old-base [area=]<url> --new-base [area=]<url> --tenant-key-env <VAR> [--bearer-env <VAR>] --report <file> [--area <a,b>] [--include-mutating --write-tenant-key-env <VAR> --compat-tenant-id <id> --allow-host <pattern>]").ConfigureAwait(false);
            await stderr.WriteLineAsync("       CompatReplay build-corpus --snapshot <dir> --out <file> (--source-root <repo root> | --skip-scan) [--fixtures <file>] [--usage <file>] [--old-ingress <dir>]").ConfigureAwait(false);
            await stderr.WriteLineAsync("       CompatReplay import-logs --snapshot <dir> --out <file> [--top <n>] --log [client=]<path> ...").ConfigureAwait(false);
            return 2;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            await stderr.WriteLineAsync($"{e.GetType().Name}: {e.Message}").ConfigureAwait(false);
            return 2;
        }
    }

    private static async Task<int> ReplayAsync(Options o, Func<string, string?> getEnv, TextWriter stdout, HttpMessageHandler? handler)
    {
        var corpusPaths = o.All("--corpus");
        if (corpusPaths.Count == 0)
        {
            throw new UsageException("--corpus is required.");
        }

        var oldBases = ParseBases(o.All("--old-base"), "--old-base");
        var newBases = ParseBases(o.All("--new-base"), "--new-base");
        var reportPath = o.Required("--report");
        var includeMutating = o.Has("--include-mutating");

        var secrets = new List<string>();
        var tenantKey = ReadSecret(o.Optional("--tenant-key-env"), getEnv, secrets);
        var bearer = ReadSecret(o.Optional("--bearer-env"), getEnv, secrets);
        string? writeKey = null;
        string? writeBearer = null;
        string? compatTenantId = null;
        if (includeMutating)
        {
            // Writes go only to the compatibility tenant: its own key, its id, and hosts that are explicitly allowed.
            writeKey = ReadSecret(o.Optional("--write-tenant-key-env")
                ?? throw new UsageException("--include-mutating needs --write-tenant-key-env (the compatibility tenant's own key, separate from --tenant-key-env)."), getEnv, secrets);
            compatTenantId = o.Optional("--compat-tenant-id")
                ?? throw new UsageException("--include-mutating needs --compat-tenant-id.");
            var allowed = o.All("--allow-host");
            if (allowed.Count == 0)
            {
                throw new UsageException("--include-mutating needs at least one --allow-host pattern, for example *.stg.example.com.");
            }

            foreach (var pattern in allowed.Where(p => !IsSafeHostPattern(p)))
            {
                throw new UsageException($"--allow-host {pattern} is too broad: * matches one DNS label and the pattern must end with at least three literal labels after the last *, for example *.stg.example.com.");
            }

            foreach (var host in oldBases.Values.Concat(newBases.Values).Select(u => u.Host).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!allowed.Any(pattern => HostMatches(pattern, host)))
                {
                    throw new UsageException($"Host {host} does not match any --allow-host pattern; writes are refused.");
                }
            }

            if (writeKey == tenantKey)
            {
                throw new UsageException("--write-tenant-key-env must name a different key than --tenant-key-env.");
            }

            writeBearer = ReadSecret(o.Optional("--write-bearer-env"), getEnv, secrets);
        }

        var areas = o.All("--area").SelectMany(a => a.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
        var rules = NormaliseRules.Load(o.Optional("--rules") ?? Path.Combine(AppContext.BaseDirectory, "rules.json"));
        var accepted = AcceptedDifferences.Load(o.Optional("--accepted") ?? Path.Combine(AppContext.BaseDirectory, "accepted-differences.json"));
        var corpus = corpusPaths.SelectMany(Corpus.Load).Select(r => ResolvePlaceholders(r, getEnv, secrets)).ToList();

        var options = new ReplayOptions(oldBases, newBases, tenantKey, writeKey, bearer, writeBearer, includeMutating, compatTenantId, areas, rules, accepted);
        var timeout = int.TryParse(o.Optional("--timeout-seconds"), out var seconds) ? seconds : 100;
        using var owned = handler is null ? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.None } : null;
        using var client = new HttpClient(handler ?? owned!, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(timeout) };

        var run = await Replayer.RunAsync(corpus, client, options).ConfigureAwait(false);

        var report = ReportWriter.Write(run, o.Optional("--title") ?? "Compatibility replay", secrets);
        var directory = Path.GetDirectoryName(Path.GetFullPath(reportPath));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(reportPath, report).ConfigureAwait(false);
        await stdout.WriteLineAsync(ReportWriter.Scrub(
            $"Compared {run.Outcomes.Count}: equal {run.EqualCount}, accepted differences {run.AcceptedCount}, unexpected differences {run.UnexpectedCount}. Report: {reportPath}", secrets)).ConfigureAwait(false);
        return run.UnexpectedCount == 0 ? 0 : 1;
    }

    /// <summary>Header values written as ${NAME} are replaced from the environment; the value joins the scrub list.</summary>
    private static ReplayRequest ResolvePlaceholders(ReplayRequest request, Func<string, string?> getEnv, List<string> secrets)
    {
        if (!request.Headers.Values.Any(Corpus.IsPlaceholder))
        {
            return request;
        }

        var headers = new Dictionary<string, string>();
        foreach (var (name, value) in request.Headers)
        {
            headers[name] = Corpus.IsPlaceholder(value)
                ? ReadSecret(Corpus.PlaceholderPattern.Match(value).Groups[1].Value, getEnv, secrets)!
                : value;
        }

        return request with { Headers = headers };
    }

    private static Dictionary<string, Uri> ParseBases(List<string> values, string option)
    {
        if (values.Count == 0)
        {
            throw new UsageException($"{option} is required.");
        }

        var bases = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            var split = System.Text.RegularExpressions.Regex.Match(value, @"^([A-Za-z][\w-]*)=(https?://.+)$");
            bases[split.Success ? split.Groups[1].Value : "*"] = BaseUri(split.Success ? split.Groups[2].Value : value);
        }

        return bases;
    }

    /// <summary>
    /// An exact host (no <c>*</c>) is fine. A pattern with a <c>*</c> must end with at least three literal labels after the
    /// last <c>*</c> (<c>*.stg.example.com</c>), so "*.example.com", "*.stg.*" and "*.com" are refused.
    /// </summary>
    internal static bool IsSafeHostPattern(string pattern)
    {
        var labels = pattern.Trim().Split('.');
        if (labels.Any(l => l.Length == 0))
        {
            return false;
        }

        var lastStar = Array.FindLastIndex(labels, l => l.Contains('*', StringComparison.Ordinal));
        if (lastStar < 0)
        {
            return labels.Length >= 2;
        }

        return labels[lastStar] == "*" && labels.Length - lastStar - 1 >= 3;
    }

    /// <summary><c>*</c> stands for exactly one DNS label; the rest is literal and the whole host must match.</summary>
    internal static bool HostMatches(string pattern, string host) =>
        System.Text.RegularExpressions.Regex.IsMatch(host,
            "^" + System.Text.RegularExpressions.Regex.Escape(pattern.Trim()).Replace("\\*", "[^.]+", StringComparison.Ordinal) + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static string? ReadSecret(string? variable, Func<string, string?> getEnv, List<string> secrets)
    {
        if (variable is null)
        {
            return null;
        }

        var value = getEnv(variable);
        if (string.IsNullOrEmpty(value))
        {
            // Name the variable only.
            throw new UsageException($"Environment variable {variable} is not set.");
        }

        secrets.Add(value);
        return value;
    }

    private static Uri BaseUri(string value) =>
        Uri.TryCreate(value.TrimEnd('/') + "/", UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri
            : throw new UsageException("A base URL must be an absolute http or https URL.");

    private static int BuildCorpus(Options o, TextWriter stdout, TextWriter stderr)
    {
        var snapshot = CorpusBuilder.LoadSnapshot(o.Required("--snapshot"));
        var fixtures = o.Optional("--fixtures") is { } f ? CorpusFixtures.Load(f) : null;
        var usage = o.Optional("--usage") is { } u ? UsageFile.Load(u).Usage : null;
        var allow = ReadAllowlist.Default;
        var skipScan = o.Has("--skip-scan");
        var sourceRoot = o.Optional("--source-root");
        if (!skipScan && sourceRoot is null)
        {
            throw new UsageException("build-corpus needs --source-root <repo root> to scan the GETs for writes (or --skip-scan to build without the scan; every GET that is not reviewed safe is then mutating).");
        }

        // The old hosts' ingress rules, for the gateway rows of cross-service paths: --old-ingress, else the reference
        // table in the repository (tools/alias-table/examples under --source-root or the current folder).
        var oldIngress = o.Optional("--old-ingress") ?? Path.Combine(sourceRoot ?? ".", "tools", "alias-table", "examples");
        IReadOnlyList<OldHostRule> oldHostRules = [];
        if (Directory.Exists(oldIngress))
        {
            oldHostRules = OldHostRules.Load(oldIngress);
        }
        else if (o.Optional("--old-ingress") is not null)
        {
            throw new UsageException($"--old-ingress {oldIngress} is not a directory.");
        }
        else
        {
            stderr.WriteLine($"WARNING: no old-ingress table at {oldIngress}: cross-service gateway rows come from the os host's rule only (pass --old-ingress).");
        }

        BuildResult result;
        if (skipScan)
        {
            stderr.WriteLine("WARNING: --skip-scan: the GETs were not scanned for writes. Every GET that is not on the reviewed-safe or read list is marked mutating, framework GETs included.");
            result = CorpusBuilder.Build(snapshot, fixtures, usage, allow, null, denyUnreviewedGets: true, oldHostRules: oldHostRules);
        }
        else
        {
            if (!Directory.Exists(sourceRoot))
            {
                throw new UsageException($"--source-root {sourceRoot} is not a directory.");
            }

            var gate = GetScanGate.Check(snapshot, new GetWriteScanner(sourceRoot!).Scan(snapshot), allow);
            if (gate.Refusals.Count > 0)
            {
                stderr.WriteLine($"Refusing to write a corpus: {gate.Refusals.Count} GET(s) were flagged by the write scan or could not be resolved, and are on neither the deny list nor the reviewed-safe list (read-allowlist.json). Deny or review each one:");
                foreach (var refusal in gate.Refusals)
                {
                    stderr.WriteLine("  " + refusal);
                }

                return 2;
            }

            result = CorpusBuilder.Build(snapshot, fixtures, usage, allow, gate.Unresolved, oldHostRules: oldHostRules);
        }

        var output = o.Required("--out");
        Corpus.Save(output, result.Requests);
        stdout.WriteLine($"Wrote {result.Requests.Count} requests ({result.Requests.Count(r => r.Mutates)} mutating, {result.Requests.Count(r => r.Tags?.Contains("manual") == true)} manual) to {output}.");
        foreach (var missing in result.UnmatchedUsage)
        {
            stdout.WriteLine($"Usage without a snapshot endpoint: {missing.Client} {missing.Method} {missing.Area} {missing.Template}");
        }

        return 0;
    }

    private static int ImportLogs(Options o, TextWriter stdout)
    {
        var snapshot = CorpusBuilder.LoadSnapshot(o.Required("--snapshot"));
        var top = int.TryParse(o.Optional("--top"), out var n) ? n : 50;
        var logs = o.All("--log");
        if (logs.Count == 0)
        {
            throw new UsageException("At least one --log [client=]<path> is required.");
        }

        var readers = new List<StreamReader>();
        try
        {
            var sources = new List<LogSource>();
            foreach (var log in logs)
            {
                var split = log.IndexOf('=', StringComparison.Ordinal);
                var client = split > 0 ? log[..split] : Path.GetFileNameWithoutExtension(log);
                var reader = new StreamReader(split > 0 ? log[(split + 1)..] : log);
                readers.Add(reader);
                sources.Add(new LogSource(client, reader));
            }

            var result = AccessLogImporter.Import(sources, snapshot, top);
            var output = o.Required("--out");
            File.WriteAllText(output, JsonSerializer.Serialize(new UsageFile(result.Usage, result.Unmatched), Corpus.Options) + "\n");
            stdout.WriteLine($"Wrote {result.Usage.Count} usage entries and {result.Unmatched.Count} unmatched paths to {output}.");
            return 0;
        }
        finally
        {
            readers.ForEach(r => r.Dispose());
        }
    }

    private static Options Parse(IEnumerable<string> args)
    {
        var values = new List<(string Key, string? Value)>();
        using var e = args.GetEnumerator();
        while (e.MoveNext())
        {
            var key = e.Current;
            if (!key.StartsWith("--", StringComparison.Ordinal))
            {
                throw new UsageException($"Unexpected argument {key}.");
            }

            if (Flags.Contains(key))
            {
                values.Add((key, null));
            }
            else
            {
                values.Add((key, e.MoveNext() ? e.Current : throw new UsageException($"{key} needs a value.")));
            }
        }

        return new Options(values);
    }

    private sealed class UsageException(string message) : Exception(message);

    private sealed class Options(List<(string Key, string? Value)> values)
    {
        public bool Has(string key) => values.Any(v => v.Key == key);

        public string? Optional(string key) => values.LastOrDefault(v => v.Key == key).Value;

        public string Required(string key) => Optional(key) ?? throw new UsageException($"{key} is required.");

        public List<string> All(string key) => values.Where(v => v.Key == key && v.Value is not null).Select(v => v.Value!).ToList();
    }
}
