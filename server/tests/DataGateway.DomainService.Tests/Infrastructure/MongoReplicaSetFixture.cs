using Blocks.TestSupport;
using MongoDB.Driver;

namespace DataGateway.DomainService.Tests.Infrastructure;

/// <summary>
/// <see cref="MongoFixture"/> on a one-node replica set (EphemeralMongo), for the batch transactions (spec §12). A run
/// against an existing replica set sets <c>BLOCKS_DATA_TEST_MONGO_RS_URI</c>. Each test uses its own database.
/// </summary>
public sealed class MongoReplicaSetFixture : IDisposable
{
    private readonly EphemeralMongoServer? _runner;

    public MongoReplicaSetFixture()
    {
        var localUri = Environment.GetEnvironmentVariable("BLOCKS_DATA_TEST_MONGO_RS_URI");
        ConnectionString = string.IsNullOrWhiteSpace(localUri)
            ? (_runner = EphemeralMongoServer.Start(singleNodeReplicaSet: true)).ConnectionString
            : localUri;
        Client = new MongoClient(ConnectionString);
    }

    public string ConnectionString { get; }

    public IMongoClient Client { get; }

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

[CollectionDefinition("MongoReplicaSet")]
public sealed class MongoReplicaSetCollection : ICollectionFixture<MongoReplicaSetFixture>
{
}
