using Blocks.TestSupport;
using MongoDB.Driver;

namespace SecretsMerge.Tests;

/// <summary>
/// A throwaway mongod (EphemeralMongo, as in blocks-data's tests) for the whole run. Set
/// <c>BLOCKS_TEST_MONGO_URI</c> to use a running server instead. Each test uses its own database.
/// </summary>
public sealed class MongoFixture : IDisposable
{
    private readonly EphemeralMongoServer? _runner;

    public MongoFixture()
    {
        var localUri = Environment.GetEnvironmentVariable("BLOCKS_TEST_MONGO_URI");
        if (!string.IsNullOrWhiteSpace(localUri))
        {
            ConnectionString = localUri;
        }
        else
        {
            // Small cache and journal; its data folder is removed on dispose (or at a later start if the host was killed).
            _runner = EphemeralMongoServer.Start();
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
