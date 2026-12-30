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
    /// <c>ConfigureWorker</c> (its message consumers) is replaced by the test seam and not listed. A service registered
    /// by a factory is listed by the factory's return type (the gateway's after-write queue, #385).
    /// </summary>
    public IReadOnlyList<Type?> HostedServiceTypes =>
        [.. Services.Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType ?? d.ImplementationInstance?.GetType() ?? d.ImplementationFactory?.Method.ReturnType)];

    public IConfiguration Configuration => Host.Services.GetRequiredService<IConfiguration>();

    /// <summary>
    /// The composed <c>Worker</c>'s routes (<c>QueueRoutes&lt;T&gt;</c> singletons), per message type name: queue to the
    /// handler's service type. Empty for other hosts.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, Type>> RoutedHandlers =>
        Services
            .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(global::Worker.Routing.QueueRoutes<>))
            .ToDictionary(
                d => d.ServiceType.GetGenericArguments()[0].Name,
                d => (IReadOnlyDictionary<string, Type>)((IReadOnlyDictionary<string, global::Worker.Routing.QueueRoute>)d.ImplementationInstance!
                    .GetType().GetProperty("Routes")!.GetValue(d.ImplementationInstance)!)
                    .ToDictionary(r => r.Key, r => r.Value.Handler, StringComparer.OrdinalIgnoreCase));

    public void Dispose() => Host.Dispose();
}

/// <summary>
/// Builds a worker's host the way its <c>Program</c> does, minus the vault bootstrap: the secret points at the
/// test Mongo, where the document <c>blocks-secret-os-net-react</c> is seeded. <c>modules</c>, when given, is the
/// <c>Worker:Modules</c> value (the composed <c>Worker</c> host runs only those parts; unset runs all).
/// <c>genesisWorkers</c>, when given, registers services where Genesis's <c>ConfigureWorker</c> would (last).
/// </summary>
public static class WorkerHostFactory
{
    public const string RabbitConnection = "amqp://guest:guest@localhost:5672";

    public static BuiltWorkerHost BuildFor<TProgram>(
        Action<IMongoDatabase>? seed = null,
        string messageConnectionString = RabbitConnection,
        string? modules = null,
        Action<IServiceCollection>? genesisWorkers = null)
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
        var builder = TProgram.CreateHostBuilder([], secret, (services, config) =>
        {
            messageConfiguration = config;
            genesisWorkers?.Invoke(services);
        });
        if (modules is not null)
        {
            // Last source, as an environment variable (Worker__Modules) would be in production.
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { [WorkerModules.SectionKey] = modules }));
        }

        // The secret resolver is chosen by the test's own areas, never by a Functions__SecretResolver variable the machine happens to set.
        builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Functions:SecretResolver"] = null }));

        var host = builder
            .ConfigureServices(services => captured = services)
            .Build();
        return new BuiltWorkerHost(host, captured!, secret, messageConfiguration!);
    }
}
