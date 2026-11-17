using System.Diagnostics;
using Blocks.Genesis;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Localization.DomainService.Tests.Routing;

/// <summary>Isolated databases on local MongoDB; this does not validate independent deployed clusters.</summary>
internal sealed class TenantPlacementFixture : IDisposable
{
    private readonly ActivitySource _activity = new("TenantPlacementTests");
    private readonly string _prefix = "blocks_routing_" + Guid.NewGuid().ToString("N");
    public Mock<ITenants> Tenants { get; } = new(MockBehavior.Strict);
    public MongoDbContextProvider Provider { get; }
    public BlocksSecret Secret { get; }
    public IMongoDatabase Main => Provider.GetDatabase(Secret.DatabaseConnectionString, Secret.RootDatabaseName);
    public IMongoDatabase Dev => Provider.GetDatabase("dev");
    public IMongoDatabase Other => Provider.GetDatabase("other");

    /// <summary>The shared EphemeralMongo server (or BLOCKS_TEST_MONGO_URI), tagged with an application name.</summary>
    private static string ConnectionString(string appName)
    {
        var url = new MongoUrlBuilder(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString) { ApplicationName = appName };
        return url.ToString();
    }

    public TenantPlacementFixture()
    {
        Secret = new BlocksSecret
        {
            DatabaseConnectionString = ConnectionString("routing-main"),
            DevDatabaseConnectionString = ConnectionString("routing-dev"),
            OtherDatabaseConnectionString = ConnectionString("routing-other"),
            RootDatabaseName = _prefix + "_main"
        };
        Tenants.Setup(t => t.GetTenantDatabaseConnectionString("root")).Returns((Secret.RootDatabaseName, Secret.DatabaseConnectionString));
        Tenants.Setup(t => t.GetTenantDatabaseConnectionString("dev")).Returns((_prefix + "_dev", Secret.DevDatabaseConnectionString));
        Tenants.Setup(t => t.GetTenantDatabaseConnectionString("other")).Returns((_prefix + "_other", Secret.OtherDatabaseConnectionString));
        Provider = new MongoDbContextProvider(NullLogger<MongoDbContextProvider>.Instance, Tenants.Object, _activity);
        // Fail visibly when the local integration prerequisite is absent.
        Main.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
    }

    public void Dispose()
    {
        var client = new MongoClient(Secret.DatabaseConnectionString);
        foreach (var suffix in new[] { "_main", "_dev", "_other" })
            client.DropDatabase(_prefix + suffix);
        _activity.Dispose();
        BlocksContext.ClearContext();
    }
}
