using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using EphemeralMongo;

namespace Blocks.TestSupport;

/// <summary>
/// One EphemeralMongo mongod for a test process (see <see cref="MongoIntegrationFixture"/>). It keeps its data in its
/// own folder under <c>$TMPDIR/ephemeral-mongo/data</c> and deletes that folder when disposed: WiredTiger's journal
/// would otherwise leave about 200 MB per run behind. The cache is 0.25 GB and journal files are 10 MB and not
/// preallocated (the default is 100 MB files with preallocation), enough for tests. A test host is often ended without
/// running <c>ProcessExit</c>, so each folder names its owning process (<see cref="OwnerFile"/>), and the next start
/// removes the folders whose owner is gone.
/// </summary>
public sealed class EphemeralMongoServer : IDisposable
{
    /// <summary>The mongod arguments that keep a test server small.</summary>
    public static readonly string[] SmallServerArguments =
    [
        "--wiredTigerCacheSizeGB", "0.25",
        "--wiredTigerEngineConfigString", "log=(prealloc=false,file_max=10MB)",
    ];

    /// <summary>The file in each data folder holding the id of the test process that owns it.</summary>
    public const string OwnerFile = "owner.pid";

    private readonly IMongoRunner _runner;
    private int _disposed;

    private EphemeralMongoServer(IMongoRunner runner, string dataDirectory)
    {
        _runner = runner;
        DataDirectory = dataDirectory;
    }

    public string ConnectionString => _runner.ConnectionString;

    /// <summary>The mongod's <c>--dbpath</c>, removed on <see cref="Dispose"/>.</summary>
    public string DataDirectory { get; }

    public static EphemeralMongoServer Start()
    {
        var root = Path.Combine(Path.GetTempPath(), "ephemeral-mongo", "data");
        RemoveFoldersOfExitedProcesses(root);
        var dataDirectory = Path.Combine(root, "blocks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(Path.Combine(dataDirectory, OwnerFile), Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        try
        {
            var runner = MongoRunner.Run(new MongoRunnerOptions
            {
                UseSingleNodeReplicaSet = false,
                DataDirectory = dataDirectory,
                AdditionalArguments = SmallServerArguments,
            });
            return new EphemeralMongoServer(runner, dataDirectory);
        }
        catch
        {
            DeleteDirectory(dataDirectory);
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        try
        {
            _runner.Dispose();
        }
        finally
        {
            DeleteDirectory(DataDirectory);
        }
    }

    /// <summary>Removes this class's folders whose owning test process has exited (their mongod stops with it).</summary>
    private static void RemoveFoldersOfExitedProcesses(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(root, "blocks-*"))
        {
            try
            {
                var owner = Path.Combine(directory, OwnerFile);
                if (File.Exists(owner)
                    && int.TryParse(File.ReadAllText(owner).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                    && !IsRunning(pid))
                {
                    DeleteDirectory(directory);
                }
            }
            catch (IOException)
            {
                // Another test process is removing it.
            }
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Deletes the folder, retrying briefly while the stopping mongod still holds files.</summary>
    private static void DeleteDirectory(string directory)
    {
        for (var attempt = 0; attempt < 20 && Directory.Exists(directory); attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                Thread.Sleep(250);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(250);
            }
        }
    }
}
