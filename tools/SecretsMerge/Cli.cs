using Blocks.Hosting.Configuration;
using MongoDB.Driver;

namespace SecretsMerge;

/// <summary>
/// <c>plan | write [--replace] | check</c>. Prints key names, statuses and areas only, never a value; error text is
/// our own (key names) or an exception type name, never an exception message that could carry text from the data.
/// Exit codes: 0 ok, 1 unresolved keys, drift, or an existing target, 2 usage, connection or missing source document.
/// </summary>
public static class Cli
{
    public const string ConnectionVariable = "SECRETS_MERGE_MONGO";
    public const string RootDatabaseVariable = "SECRETS_MERGE_ROOT_DB";

    private const string _usage =
        "usage: SecretsMerge plan | write [--replace] | check   [--resolutions <path>]\n"
        + $"environment: {ConnectionVariable} (connection string), {RootDatabaseVariable} (root database name)";

    public static async Task<int> RunAsync(
        string[] args, Func<string, string?> getEnvironmentVariable, TextWriter stdout, TextWriter stderr)
    {
        string? command = null;
        string? resolutionsPath = null;
        var replace = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--replace":
                    replace = true;
                    break;
                case "--resolutions" when i + 1 < args.Length:
                    resolutionsPath = args[++i];
                    break;
                case "plan" or "write" or "check" when command is null:
                    command = args[i];
                    break;
                default:
                    return Usage(stderr);
            }
        }

        if (command is null || (replace && command != "write"))
        {
            return Usage(stderr);
        }

        var connection = getEnvironmentVariable(ConnectionVariable);
        var databaseName = getEnvironmentVariable(RootDatabaseVariable);
        if (string.IsNullOrWhiteSpace(connection) || string.IsNullOrWhiteSpace(databaseName))
        {
            await stderr.WriteLineAsync($"error: set {ConnectionVariable} and {RootDatabaseVariable}.");
            return 2;
        }

        try
        {
            var resolutions = Resolutions.Load(resolutionsPath ?? Path.Combine(AppContext.BaseDirectory, "resolutions.json"));
            var root = new MongoClient(connection).GetDatabase(databaseName);

            return command switch
            {
                "plan" => Plan(root, resolutions, stdout),
                "write" => await WriteAsync(root, resolutions, replace, stdout),
                _ => Check(root, resolutions, stdout),
            };
        }
        catch (DocumentExistsException exception)
        {
            await stderr.WriteLineAsync("refused: " + exception.Message);
            return 1;
        }
        catch (Exception exception) when (exception is SourceDocumentNotFoundException or InvalidDataException or InvalidOperationException)
        {
            // Our own messages: key names and file names only.
            await stderr.WriteLineAsync("error: " + exception.Message);
            return 2;
        }
        catch (Exception exception)
        {
            await stderr.WriteLineAsync($"error: {exception.GetType().Name} (check {ConnectionVariable} and {RootDatabaseVariable}).");
            return 2;
        }
    }

    private static int Usage(TextWriter stderr)
    {
        stderr.WriteLine(_usage);
        return 2;
    }

    private static MergeResult MergeSources(IMongoDatabase root, Resolutions resolutions)
    {
        var byArea = SourceReader.Sources.ToDictionary(
            source => source.Key,
            source => SourceReader.Read(root, source.Value));
        return SecretsMerger.Merge(byArea, resolutions);
    }

    private static void PrintReport(MergeResult result, TextWriter stdout)
    {
        foreach (var line in result.Report)
        {
            stdout.WriteLine($"{line.Status,-10} {line.Key}  [{string.Join(", ", line.Areas)}]");
        }

        var counts = result.Report.GroupBy(r => r.Status).OrderBy(g => g.Key)
            .Select(g => $"{g.Key} {g.Count()}");
        stdout.WriteLine($"{(result.Ok ? "ok" : "NOT ok")}: {string.Join(", ", counts)}");
    }

    private static int Plan(IMongoDatabase root, Resolutions resolutions, TextWriter stdout)
    {
        var result = MergeSources(root, resolutions);
        PrintReport(result, stdout);
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> WriteAsync(IMongoDatabase root, Resolutions resolutions, bool replace, TextWriter stdout)
    {
        var result = MergeSources(root, resolutions);
        PrintReport(result, stdout);
        if (!result.Ok)
        {
            stdout.WriteLine("nothing written: resolve the keys above in resolutions.json.");
            return 1;
        }

        var document = new Dictionary<string, string?>(result.Document, StringComparer.OrdinalIgnoreCase);
        if (replace && DocumentWriter.ReadExisting(root) is { } existing)
        {
            // Keys left to a person ("manual") were added by hand; replacing must not drop them.
            foreach (var (key, value) in existing.Where(e => resolutions.Find(e.Key)?.Kind == ResolutionKind.Manual))
            {
                document[key] = value;
                stdout.WriteLine($"kept       {key}  [manual]");
            }
        }

        await DocumentWriter.WriteAsync(root, document, replace);
        stdout.WriteLine($"written: {ServiceSecretDocument.Key} ({document.Count} keys).");
        return 0;
    }

    private static int Check(IMongoDatabase root, Resolutions resolutions, TextWriter stdout)
    {
        var result = MergeSources(root, resolutions);
        if (!result.Ok)
        {
            PrintReport(result, stdout);
            return 1;
        }

        var stored = DocumentWriter.ReadExisting(root);
        if (stored is null)
        {
            stdout.WriteLine($"missing    {ServiceSecretDocument.Key} (document not found)");
            return 1;
        }

        var problems = 0;
        foreach (var (key, value) in result.Document.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!stored.TryGetValue(key, out var storedValue))
            {
                stdout.WriteLine($"missing    {key}");
                problems++;
            }
            else if (!string.Equals(storedValue, value, StringComparison.Ordinal))
            {
                stdout.WriteLine($"drift      {key}");
                problems++;
            }
        }

        foreach (var manual in result.Report.Where(r => r.Status == KeyStatus.Manual && !stored.ContainsKey(r.Key)))
        {
            stdout.WriteLine($"missing    {manual.Key}  [manual: add the agreed value]");
            problems++;
        }

        var expected = result.Document.Keys.Concat(result.Report.Where(r => r.Status == KeyStatus.Manual).Select(r => r.Key))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var extra in stored.Keys.Where(k => !expected.Contains(k) && resolutions.Find(k)?.Kind != ResolutionKind.Manual)
                     .OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            stdout.WriteLine($"extra      {extra}  [not from the sources; not counted]");
        }

        stdout.WriteLine(problems == 0 ? "ok: stored document matches a fresh merge." : $"NOT ok: {problems} key(s) drifted or missing.");
        return problems == 0 ? 0 : 1;
    }
}
