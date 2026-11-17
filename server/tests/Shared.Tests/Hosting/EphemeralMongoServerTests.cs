using System.Diagnostics;
using System.Globalization;
using Blocks.TestSupport;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Shared.Tests.Hosting;

/// <summary>
/// The shared test mongod (<see cref="MongoIntegrationFixture"/>) removes its data folder when it is disposed (each one
/// left behind is about 200 MB), runs with a 0.25 GB WiredTiger cache, and does not preallocate 100 MB journal files.
/// </summary>
public sealed class EphemeralMongoServerTests
{
    [Fact]
    public void The_data_folder_is_gone_after_dispose()
    {
        string dataDirectory;
        using (var server = EphemeralMongoServer.Start())
        {
            dataDirectory = server.DataDirectory;
            Directory.Exists(dataDirectory).Should().BeTrue();
            new MongoClient(server.ConnectionString).GetDatabase("probe").GetCollection<BsonDocument>("c")
                .InsertOne(new BsonDocument("x", 1));
        }

        Directory.Exists(dataDirectory).Should().BeFalse();
    }

    [Fact]
    public void A_running_server_holds_the_lock_of_its_folder()
    {
        using var server = EphemeralMongoServer.Start();
        File.Exists(Path.Combine(server.DataDirectory, "owner.lock")).Should().BeTrue();

        var open = () => new FileStream(Path.Combine(server.DataDirectory, "owner.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        open.Should().Throw<IOException>("the owning test process holds the lock for the server's lifetime");
    }

    [Fact]
    public void A_folder_whose_lock_is_held_is_never_removed_whatever_its_pid_says()
    {
        // Another PID namespace (a container sharing TMPDIR): its pid means nothing here, but its lock is still held.
        var held = NewFolder("blocks-held-");
        File.WriteAllText(Path.Combine(held, "owner.pid"), DeadProcessId().ToString(CultureInfo.InvariantCulture));
        try
        {
            using (new FileStream(Path.Combine(held, "owner.lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using (EphemeralMongoServer.Start())
                {
                }

                Directory.Exists(held).Should().BeTrue("its owner still holds the lock");
            }
        }
        finally
        {
            Directory.Delete(held, recursive: true);
        }
    }

    [Fact]
    public void A_folder_whose_lock_is_free_is_removed_at_the_next_start()
    {
        // A test host is often killed without running ProcessExit; the kernel then releases its lock.
        var released = NewFolder("blocks-released-");
        File.WriteAllText(Path.Combine(released, "owner.lock"), string.Empty);
        try
        {
            using (EphemeralMongoServer.Start())
            {
            }

            Directory.Exists(released).Should().BeFalse("nobody holds its lock");
        }
        finally
        {
            if (Directory.Exists(released))
            {
                Directory.Delete(released, recursive: true);
            }
        }
    }

    private static string NewFolder(string prefix)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ephemeral-mongo", "data", prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void The_mongod_runs_with_a_small_cache_and_small_journal_files()
    {
        using var server = EphemeralMongoServer.Start();
        var admin = new MongoClient(server.ConnectionString).GetDatabase("admin");
        admin.GetCollection<BsonDocument>("c").InsertOne(new BsonDocument("x", 1));

        var options = admin.RunCommand<BsonDocument>(new BsonDocument("getCmdLineOpts", 1))["parsed"].AsBsonDocument;
        var wiredTiger = options["storage"]["wiredTiger"]["engineConfig"].AsBsonDocument;
        wiredTiger["cacheSizeGB"].ToDouble().Should().Be(0.25);
        var journal = Path.Combine(server.DataDirectory, "journal");
        Directory.GetFiles(journal).Should().NotBeEmpty()
            .And.OnlyContain(f => new FileInfo(f).Length <= 10 * 1024 * 1024, "journal files are at most 10 MB, not 100 MB, and none is preallocated");
    }

    private static int DeadProcessId()
    {
        using var process = Process.Start(new ProcessStartInfo("dotnet", "--version") { RedirectStandardOutput = true })!;
        process.WaitForExit();
        return process.Id;
    }
}
