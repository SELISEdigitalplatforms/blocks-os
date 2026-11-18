using Blocks.TestSupport;
using MongoDB.Driver;

namespace DataGateway.DomainService.Tests.Infrastructure;

/// <summary>
/// Spins up a throwaway mongod (downloaded/managed by EphemeralMongo) once for
/// the whole test run and exposes a MongoClient against it. Each caller should
/// use a unique database name so tests stay isolated.
/// </summary>
public sealed class MongoFixture : IDisposable
{
    private readonly EphemeralMongoServer? _runner;
    public IMongoClient Client { get; }

    public MongoFixture()
    {
        var localUri = Environment.GetEnvironmentVariable("BLOCKS_DATA_TEST_MONGO_URI");
        if (!string.IsNullOrWhiteSpace(localUri))
        {
            Client = new MongoClient(localUri);
            return;
        }

        // Small cache and journal; its data folder is removed on dispose (or at a later start if the host was killed).
        _runner = EphemeralMongoServer.Start();
        Client = new MongoClient(_runner.ConnectionString);
    }

    public IMongoDatabase CreateDatabase() =>
        Client.GetDatabase("db_" + Guid.NewGuid().ToString("N"));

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
