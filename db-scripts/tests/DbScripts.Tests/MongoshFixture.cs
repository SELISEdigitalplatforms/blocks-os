using System.Collections.Concurrent;
using System.Diagnostics;
using MongoDB.Driver;

namespace DbScripts.Tests;

/// <summary>
/// A throwaway <c>mongo</c> container for the whole run. The scripts are mongosh scripts and mongosh is not installed
/// on the dev machines, so each script runs with <c>docker exec</c> inside the same container that holds the data
/// (the container's own mongosh against its own mongod); the test reads and seeds the data through the published port.
/// Set <c>DOCKER_HOST</c> as usual for a rootless Docker. Each test uses its own databases.
/// </summary>
public sealed class MongoshFixture : IDisposable
{
    private const string Image = "mongo:8";
    private readonly string _container = "db-scripts-tests-" + Guid.NewGuid().ToString("N")[..12];
    private readonly ConcurrentDictionary<string, string> _variants = new(StringComparer.Ordinal);

    public MongoshFixture()
    {
        Docker("run", "-d", "--rm", "--name", _container, "-p", "127.0.0.1::27017", Image).ThrowIfFailed();
        var mapping = Docker("port", _container, "27017/tcp").ThrowIfFailed().Output.Split('\n')[0].Trim();
        var port = mapping[(mapping.LastIndexOf(':') + 1)..];
        ConnectionString = $"mongodb://127.0.0.1:{port}/?directConnection=true";
        Client = new MongoClient(ConnectionString);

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

        // The two scripts (db-scripts/*.js; seed files are never in the repository), as they are run.
        Docker("exec", _container, "mkdir", "-p", "/work/db-scripts").ThrowIfFailed();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "db-scripts"), "*.js"))
        {
            Docker("cp", file, _container + ":/work/db-scripts/" + Path.GetFileName(file)).ThrowIfFailed();
        }
    }

    public IMongoClient Client { get; }

    /// <summary>The connection string of the published port (for Genesis's own loader in the tests).</summary>
    public string ConnectionString { get; }

    public static string NewDatabaseName() => "db_" + Guid.NewGuid().ToString("N");

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "db-scripts", "seed-root.js")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repo root not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The text of a fake seed file of the test project (Fixtures/).</summary>
    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    /// <summary>The script's text as it is in the repository.</summary>
    public static string ScriptText(string script) => File.ReadAllText(Path.Combine(RepoRoot(), "db-scripts", script));

    /// <summary>The ROOT_MONGO_URI the scripts get: the container's own mongod, as seen from inside it.</summary>
    public const string RootUri = "mongodb://127.0.0.1:27017";

    /// <summary>
    /// Runs a script as <c>mongosh --nodb --file</c> (no connection string in the arguments; the script opens
    /// <c>ROOT_MONGO_URI</c> from its environment, with <c>ROOT_DB</c>). <paramref name="script"/> is a file of
    /// db-scripts/ or a path in the container (from <see cref="PutFile"/>). <paramref name="apply"/> sets <c>APPLY=true</c>;
    /// <paramref name="expectedDb"/> is <c>EXPECTED_DB</c> (default the root database; empty: not set), and
    /// <paramref name="expectedHost"/> is <c>EXPECTED_HOST</c> (default 127.0.0.1; empty: not set). <paramref name="env"/>
    /// is the script's other settings (it may override ROOT_MONGO_URI).
    /// </summary>
    public ScriptResult Run(string script, string rootDb, IDictionary<string, string>? env = null, bool apply = true, string? expectedDb = null, string? expectedHost = null)
    {
        var all = new Dictionary<string, string>(env ?? new Dictionary<string, string>());
        all.TryAdd("ROOT_MONGO_URI", RootUri);
        all["ROOT_DB"] = rootDb;
        if (apply)
        {
            all["APPLY"] = "true";
        }

        if (expectedDb != string.Empty && (apply || expectedDb is not null))
        {
            all["EXPECTED_DB"] = expectedDb ?? rootDb;
        }

        if (expectedHost != string.Empty && (apply || expectedHost is not null))
        {
            all["EXPECTED_HOST"] = expectedHost ?? "127.0.0.1";
        }

        var args = new List<string> { "exec" };
        foreach (var (key, value) in all)
        {
            args.Add("-e");
            args.Add($"{key}={value}");
        }

        var path = script.StartsWith('/') ? script : "/work/db-scripts/" + script;
        args.AddRange([_container, "mongosh", "--nodb", "--quiet", "--file", path]);
        return Docker([.. args]);
    }

    /// <summary>Puts a text file into the container (a seed file, or a script variant) and returns its path there.</summary>
    public string PutFile(string content, string extension = ".json")
    {
        var local = Path.Combine(Path.GetTempPath(), "db-scripts-" + Guid.NewGuid().ToString("N") + extension);
        File.WriteAllText(local, content);
        try
        {
            var remote = "/work/" + Path.GetFileName(local);
            Docker("cp", local, _container + ":" + remote).ThrowIfFailed();
            return remote;
        }
        finally
        {
            File.Delete(local);
        }
    }

    /// <summary>A copy of a script with its text changed (for example other merge rules), put into the container once.</summary>
    public string Variant(string script, Func<string, string> change)
    {
        var text = change(ScriptText(script));
        return _variants.GetOrAdd(text, t => PutFile(t, ".js"));
    }

    public void Dispose()
    {
        try
        {
            Docker("rm", "-f", "-v", _container);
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
