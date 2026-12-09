using System;
using System.IO;
using System.Threading;
using EphemeralMongo;

namespace Blocks.TestSupport;

/// <summary>
/// One EphemeralMongo mongod for a test fixture (<see cref="MongoIntegrationFixture"/> and the other Mongo fixtures). It
/// keeps its data in its own folder under <c>$TMPDIR/ephemeral-mongo/data</c> and deletes that folder when disposed:
/// WiredTiger's journal would otherwise leave about 200 MB per run behind. The cache is 0.25 GB, enough for tests.
/// <para>
/// A test host is often ended without running <c>ProcessExit</c>. So the owning process holds an exclusive OS lock on
/// <see cref="LockFile"/> in its folder for the server's lifetime (the kernel releases it when the process ends), and
/// the next start removes every <c>blocks-*</c> folder whose lock it can take. Liveness is decided by the lock, never by
/// a process id, so a process in another PID namespace sharing the folder (a container, a sandbox) is never mistaken for
/// a dead one. A folder without a lock file is left alone.
/// </para>
/// </summary>
public sealed class EphemeralMongoServer : IDisposable
{
    /// <summary>
    /// The mongod arguments that keep a test server small. No <c>--wiredTigerEngineConfigString</c>: mongod 8.3+ (what
    /// EphemeralMongo's <c>V8</c> now downloads) refuses to start on <c>log=(prealloc=…,file_max=…)</c>, and the journal
    /// files go away with the data folder on <see cref="Dispose"/> anyway.
    /// </summary>
    public static readonly string[] SmallServerArguments =
    [
        "--wiredTigerCacheSizeGB", "0.25",
    ];

    /// <summary>The file in each data folder that its owning test process keeps locked (exclusive) while it runs.</summary>
    public const string LockFile = "owner.lock";

    private readonly IMongoRunner _runner;
    private readonly FileStream _lock;
    private int _disposed;

    private EphemeralMongoServer(IMongoRunner runner, FileStream ownerLock, string dataDirectory)
    {
        _runner = runner;
        _lock = ownerLock;
        DataDirectory = dataDirectory;
    }

    public string ConnectionString => _runner.ConnectionString;

    /// <summary>The mongod's <c>--dbpath</c>, removed on <see cref="Dispose"/>.</summary>
    public string DataDirectory { get; }

    /// <param name="singleNodeReplicaSet">A one-node replica set (change streams, transactions) instead of a standalone mongod.</param>
    public static EphemeralMongoServer Start(bool singleNodeReplicaSet = false)
    {
        var root = Path.Combine(Path.GetTempPath(), "ephemeral-mongo", "data");
        RemoveUnlockedFolders(root);
        var dataDirectory = Path.Combine(root, "blocks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        var ownerLock = new FileStream(Path.Combine(dataDirectory, LockFile), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var runner = MongoRunner.Run(new MongoRunnerOptions
            {
                UseSingleNodeReplicaSet = singleNodeReplicaSet,
                DataDirectory = dataDirectory,
                AdditionalArguments = SmallServerArguments,
            });
            return new EphemeralMongoServer(runner, ownerLock, dataDirectory);
        }
        catch
        {
            DeleteDirectory(dataDirectory);
            ownerLock.Dispose();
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
            _lock.Dispose();
        }
    }

    /// <summary>Removes this class's folders whose lock nobody holds: their owning process has ended.</summary>
    private static void RemoveUnlockedFolders(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(root, "blocks-*"))
        {
            var lockPath = Path.Combine(directory, LockFile);
            if (!File.Exists(lockPath))
            {
                continue; // being created, or not ours to judge
            }

            try
            {
                // Held while deleting, so a second cleaner cannot take it at the same time.
                using var taken = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                DeleteDirectory(directory);
            }
            catch (IOException)
            {
                // Locked: its owner runs. Or already removed by another cleaner.
            }
            catch (UnauthorizedAccessException)
            {
                // Not ours.
            }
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
