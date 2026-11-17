using System.Diagnostics;
using MongoDB.Driver;

namespace EnvSetup.Tests;

/// <summary>
/// A throwaway <c>mongo</c> container for the whole run. The scripts are mongosh scripts and mongosh is not installed
/// on the dev machines, so each script runs with <c>docker exec</c> inside the same container that holds the data
/// (the container's own mongosh against its own mongod); the test reads and seeds the data through the published port.
/// Set <c>DOCKER_HOST</c> as usual for a rootless Docker. Each test uses its own databases.
/// </summary>
public sealed class MongoshFixture : IDisposable
{
    private const string Image = "mongo:8";
    private readonly string _container = "env-setup-tests-" + Guid.NewGuid().ToString("N")[..12];

    public MongoshFixture()
    {
        Docker("run", "-d", "--rm", "--name", _container, "-p", "127.0.0.1::27017", Image).ThrowIfFailed();
        var mapping = Docker("port", _container, "27017/tcp").ThrowIfFailed().Output.Split('\n')[0].Trim();
        var port = mapping[(mapping.LastIndexOf(':') + 1)..];
        Client = new MongoClient($"mongodb://127.0.0.1:{port}/?directConnection=true");

        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var ping = Docker("exec", _container, "mongosh", "--quiet", "--eval", "db.runCommand({ ping: 1 }).ok");
            if (ping.ExitCode == 0 && ping.Output.Trim() == "1")
            {
                break;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new InvalidOperationException("mongo container did not become ready: " + ping.Output);
            }

            Thread.Sleep(500);
        }

        // The tools folder (scripts, seed file) and the endpoint snapshot, as the scripts find them next to themselves.
        var root = RepoRoot();
        Docker("exec", _container, "mkdir", "-p", "/work/tools").ThrowIfFailed();
        Docker("cp", Path.Combine(root, "tools", "env-setup"), _container + ":/work/tools/env-setup").ThrowIfFailed();
        Docker("cp", Path.Combine(root, "tools", "allowlist-twins.js"), _container + ":/work/tools/allowlist-twins.js").ThrowIfFailed();
        Docker("cp", Path.Combine(root, "server", "tests", "Api.Tests", "Parity", "snapshot"), _container + ":/work/snapshot").ThrowIfFailed();
    }

    public IMongoClient Client { get; }

    public static string NewDatabaseName() => "db_" + Guid.NewGuid().ToString("N");

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tools", "import.sh")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repo root not found above " + AppContext.BaseDirectory);
    }

    /// <summary>
    /// Runs <c>tools/&lt;script&gt;</c> with mongosh against <paramref name="rootDb"/> (the database in the connection
    /// string, as in production). <paramref name="env"/> is the script's settings.
    /// </summary>
    public ScriptResult Run(string script, string rootDb, IDictionary<string, string>? env = null)
    {
        var args = new List<string> { "exec" };
        var all = new Dictionary<string, string>(env ?? new Dictionary<string, string>());
        all.TryAdd("SNAPSHOT_DIR", "/work/snapshot");
        foreach (var (key, value) in all)
        {
            args.Add("-e");
            args.Add($"{key}={value}");
        }

        args.AddRange([_container, "mongosh", "--quiet", $"mongodb://127.0.0.1:27017/{rootDb}", "--file", "/work/tools/" + script]);
        return Docker([.. args]);
    }

    public void Dispose()
    {
        try
        {
            Docker("rm", "-f", _container);
        }
        catch (InvalidOperationException)
        {
            // best effort teardown
        }
    }

    private static ScriptResult Docker(params string[] args)
    {
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("docker did not start");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new ScriptResult(process.ExitCode, stdout.Result + stderr.Result);
    }
}

public sealed record ScriptResult(int ExitCode, string Output)
{
    public ScriptResult ThrowIfFailed()
        => ExitCode == 0 ? this : throw new InvalidOperationException($"docker exited {ExitCode}: {Output}");
}

[CollectionDefinition("Mongosh")]
public sealed class MongoshCollection : ICollectionFixture<MongoshFixture>
{
}
