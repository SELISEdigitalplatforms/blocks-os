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
    public void A_folder_left_by_a_test_process_that_is_gone_is_removed_at_the_next_start()
    {
        // A test host is often killed without running ProcessExit, so the shared server's folder stays behind.
        var root = Path.Combine(Path.GetTempPath(), "ephemeral-mongo", "data");
        var stale = Path.Combine(root, "blocks-stale-" + Guid.NewGuid().ToString("N"));
        var live = Path.Combine(root, "blocks-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stale);
        Directory.CreateDirectory(live);
        File.WriteAllText(Path.Combine(stale, EphemeralMongoServer.OwnerFile), DeadProcessId().ToString(CultureInfo.InvariantCulture));
        File.WriteAllText(Path.Combine(live, EphemeralMongoServer.OwnerFile), Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        try
        {
            using (EphemeralMongoServer.Start())
            {
            }

            Directory.Exists(stale).Should().BeFalse("its owner process has exited");
            Directory.Exists(live).Should().BeTrue("a running test process (another project's) still owns it");
        }
        finally
        {
            Directory.Delete(live, recursive: true);
            if (Directory.Exists(stale))
            {
                Directory.Delete(stale, recursive: true);
            }
        }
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
