using EphemeralMongo;
using MongoDB.Driver;

namespace Shared.Tests.Hosting;

/// <summary>
/// A throwaway mongod (EphemeralMongo, as in blocks-data's tests) for the whole run. Set
/// <c>BLOCKS_TEST_MONGO_URI</c> to use a running server instead. Each test uses its own database.
/// </summary>
public sealed class MongoFixture : IDisposable
{
    private readonly IMongoRunner? _runner;

    public MongoFixture()
    {
        var localUri = Environment.GetEnvironmentVariable("BLOCKS_TEST_MONGO_URI");
        if (!string.IsNullOrWhiteSpace(localUri))
        {
            ConnectionString = localUri;
        }
        else
        {
            _runner = MongoRunner.Run(new MongoRunnerOptions { UseSingleNodeReplicaSet = false });
            ConnectionString = _runner.ConnectionString;
        }

        Client = new MongoClient(ConnectionString);
    }

    public string ConnectionString { get; }

    public IMongoClient Client { get; }

    public static string NewDatabaseName() => "db_" + Guid.NewGuid().ToString("N");

    public void Dispose()
    {
        try
        {
            _runner?.Dispose();
        }
        catch
        {
            // best effort teardown
        }
    }
}

[CollectionDefinition("Mongo")]
public sealed class MongoCollection : ICollectionFixture<MongoFixture>
{
}
