using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Workers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Workers.Tests;

/// <summary>A worker host built (not started) against a throwaway Mongo database.</summary>
public sealed class BuiltWorkerHost(IHost host, IServiceCollection services, BlocksSecret secret, MessageConfiguration messageConfiguration) : IDisposable
{
    public IHost Host { get; } = host;
    public IServiceCollection Services { get; } = services;
    public BlocksSecret Secret { get; } = secret;

    /// <summary>What the host handed to Genesis <c>ConfigureWorker</c>.</summary>
    public MessageConfiguration MessageConfiguration { get; } = messageConfiguration;
    /// <summary>
    /// Implementation types registered as <see cref="IHostedService"/> by the host's own code. Genesis's
    /// <c>ConfigureWorker</c> (its message consumers) is replaced by the test seam and not listed.
    /// </summary>
    public IReadOnlyList<Type?> HostedServiceTypes =>
        [.. Services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType)];

    public IConfiguration Configuration => Host.Services.GetRequiredService<IConfiguration>();

    public void Dispose() => Host.Dispose();
}

/// <summary>
/// Builds a worker's host the way its <c>Program</c> does, minus the vault bootstrap: the secret points at the
/// test Mongo, where the document <c>blocks-secret-os-net-react</c> is seeded. <c>modules</c>, when given, is the
/// <c>Worker:Modules</c> value (the composed <c>Worker</c> host runs only those parts; unset runs all).
/// </summary>
public static class WorkerHostFactory
{
    public const string RabbitConnection = "amqp://guest:guest@localhost:5672";

    public static BuiltWorkerHost BuildFor<TProgram>(
        Action<IMongoDatabase>? seed = null,
        string messageConnectionString = RabbitConnection,
        string? modules = null)
        where TProgram : IWorkerHost
    {
        var databaseName = "db_" + Guid.NewGuid().ToString("N");
        var database = new MongoClient(MongoIntegrationFixture.ConnectionString).GetDatabase(databaseName);
        if (seed is null)
        {
            database.GetCollection<BsonDocument>("KeyValueStores").InsertOne(new BsonDocument
            {
                { "Key", ServiceSecretDocument.Key },
                { "Value", new BsonDocument { { "PeriodicPingConfiguration", new BsonDocument { { "Enabled", "false" } } } } },
            });
        }
        else
        {
            seed(database);
        }

        var secret = new BlocksSecret
        {
            DatabaseConnectionString = MongoIntegrationFixture.ConnectionString,
            RootDatabaseName = databaseName,
            MessageConnectionString = messageConnectionString,
            LmtMessageConnectionString = messageConnectionString,
            LogConnectionString = MongoIntegrationFixture.ConnectionString,
            LogDatabaseName = databaseName,
            TraceConnectionString = MongoIntegrationFixture.ConnectionString,
            TraceDatabaseName = databaseName,
            CacheConnectionString = "127.0.0.1:6399,abortConnect=false,connectTimeout=500",
        };

        IServiceCollection? captured = null;
        MessageConfiguration? messageConfiguration = null;
        var builder = TProgram.CreateHostBuilder([], secret, (_, config) => messageConfiguration = config);
        if (modules is not null)
        {
            // Last source, as an environment variable (Worker__Modules) would be in production.
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { [WorkerModules.SectionKey] = modules }));
        }

        var host = builder
            .ConfigureServices(services => captured = services)
            .Build();
        return new BuiltWorkerHost(host, captured!, secret, messageConfiguration!);
    }
}
