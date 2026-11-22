using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Blocks.Genesis;
using Functions.DomainService.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;
using Workflow.DomainService.Repositories;

namespace Workers.Tests.LogicHost;

/// <summary>A Redis and a RabbitMQ container shared by the Logic.Worker broker tests.</summary>
public sealed class LogicBrokerFixture : IAsyncLifetime
{
    public RedisContainer Redis { get; } = new RedisBuilder("redis:7.4-alpine").Build();

    public RabbitMqContainer Rabbit { get; } = new RabbitMqBuilder("rabbitmq:3.13-alpine").Build();

    public string RedisConnection => Redis.GetConnectionString() + ",abortConnect=false";

    public string RabbitConnection => Rabbit.GetConnectionString();

    public Task InitializeAsync() => Task.WhenAll(Redis.StartAsync(), Rabbit.StartAsync());

    public async Task DisposeAsync()
    {
        await Redis.DisposeAsync();
        await Rabbit.DisposeAsync();
    }

    /// <summary>Ready messages in a queue (passive declare; the queue must exist).</summary>
    public async Task<uint> MessageCountAsync(string queue)
    {
        var factory = new ConnectionFactory { Uri = new Uri(RabbitConnection) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        return (await channel.QueueDeclarePassiveAsync(queue)).MessageCount;
    }

    public async Task PurgeAsync(IEnumerable<string> queues)
    {
        var factory = new ConnectionFactory { Uri = new Uri(RabbitConnection) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        foreach (var queue in queues)
        {
            await channel.QueuePurgeAsync(queue);
        }
    }
}

[CollectionDefinition(Name)]
public sealed class LogicBrokerCollection : ICollectionFixture<LogicBrokerFixture>
{
    public const string Name = "Logic worker broker";
}

/// <summary>
/// One Logic.Worker "replica": the host's own registrations (as the composed worker builds them with only the logic module), on a real
/// Genesis <see cref="RedisClient"/>, the shared test Mongo database and a real Genesis <see cref="RabbitMessageClient"/>.
/// What else Genesis's <c>ConfigureWorker</c> would register (delegation grants, the notification publisher, ...) is a
/// recursive mock: none of it takes part in the dedupe. <see cref="Dispatcher"/> is Genesis's own <see cref="Consumer"/>,
/// the same dispatch a Genesis message worker calls.
/// </summary>
internal sealed class LogicReplica : IAsyncDisposable
{
    private readonly BuiltWorkerHost _built;
    private readonly RedisClient _redis;
    private RabbitMessageWorker? _worker;

    private LogicReplica(BuiltWorkerHost built, ServiceProvider provider, RedisClient redis, ErrorLog errors)
    {
        _built = built;
        Provider = provider;
        _redis = redis;
        Errors = errors;
    }

    public ServiceProvider Provider { get; }

    public Consumer Dispatcher => Provider.GetRequiredService<Consumer>();

    /// <summary>Warnings and errors the replica logged (for failure messages).</summary>
    public ErrorLog Errors { get; }

    public RecordingLogger<RabbitMessageWorker> WorkerLog { get; } = new();

    /// <param name="workflowCheck">When set, held in front of the workflow side's "already started?" read.</param>
    /// <param name="functionCheck">When set, held in front of the function side's "already started?" read.</param>
    public static LogicReplica Create(
        LogicBrokerFixture broker, IDbContextProvider database, IKeyValueStore keyValues,
        RaceGate? workflowCheck = null, RaceGate? functionCheck = null)
    {
        var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: broker.RabbitConnection, modules: "logic");
        var secret = built.Secret;
        secret.CacheConnectionString = broker.RedisConnection;

        var services = new ServiceCollection();
        foreach (var descriptor in built.Services.Where(d => d.ServiceType != typeof(IHostedService)))
        {
            ((ICollection<ServiceDescriptor>)services).Add(descriptor);
        }

        var errors = new ErrorLog();
        services.AddLogging(b => b.AddProvider(errors));

        // Genesis does not tell the router the source queue yet (Task 5c): both logic action queues go to the same
        // BlocksActionConsumer, so every delivery here is taken as from the workflow queue.
        services.Replace(ServiceDescriptor.Singleton<global::Worker.Routing.ISourceQueue>(
            new global::Workers.Tests.Composition.FakeSourceQueue { Current = "blocks_logic_action_workflow_listener" }));

        // What Genesis ConfigureServices registers, for real where the dedupe depends on it.
        var activitySource = new ActivitySource("Workers.Tests.Logic");
        var redis = new RedisClient(secret, activitySource);
        var messages = new Logic.Worker.LogicWorkerPart().CreateMessageConfiguration(secret);
        messages.Connection = broker.RabbitConnection;
        services.AddSingleton<IBlocksSecret>(secret);
        services.AddSingleton(activitySource);
        services.AddSingleton<ICacheClient>(redis);
        services.AddSingleton(database);
        services.AddSingleton(keyValues);
        services.AddSingleton(messages);
        services.AddSingleton<IMessageClient>(sp => new RabbitMessageClient(
            NullLogger<RabbitMessageClient>.Instance,
            new RabbitMqService(NullLogger<RabbitMqService>.Instance, messages),
            messages,
            activitySource,
            Mock.Of<IDelegationGrantFactory>()));
        if (workflowCheck is not null)
        {
            services.AddSingleton<IWorkflowExecutionRepository>(sp => workflowCheck.Before<IWorkflowExecutionRepository>(
                ActivatorUtilities.CreateInstance<WorkflowExecutionRepository>(sp), nameof(IWorkflowExecutionRepository.ExistsForActionAsync)));
        }

        if (functionCheck is not null)
        {
            services.AddSingleton<IFunctionRunRepository>(sp => functionCheck.Before<IFunctionRunRepository>(
                ActivatorUtilities.CreateInstance<FunctionRunRepository>(sp), nameof(IFunctionRunRepository.FindEventRunAsync)));
        }

        // As ConfigureWorker: the routing table from the host's consumers, and Genesis's dispatcher.
        services.AddSingleton(new RoutingTable(services));
        services.AddSingleton<Consumer>();

        FakeMissingGenesisServices(services, typeof(IConsumer<BlocksAction>));
        // The router resolves its handler per message: the handler's Genesis services too.
        FakeMissingGenesisServices(services, typeof(Logic.Worker.Consumers.Actions.BlocksActionConsumer));
        return new LogicReplica(built, services.BuildServiceProvider(), redis, errors);
    }

    /// <summary>
    /// Starts Genesis's own RabbitMQ worker on this replica, bound to <paramref name="queues"/> only (the node queues are
    /// left unconsumed so the test can count the node messages a start sends).
    /// </summary>
    public async Task StartConsumingAsync(LogicBrokerFixture broker, params ConsumerSubscription[] queues)
    {
        var configuration = new MessageConfiguration
        {
            Connection = broker.RabbitConnection,
            RabbitMqConfiguration = new Blocks.Genesis.RabbitMqConfiguration { ConsumerSubscriptions = [.. queues] },
        };
        _worker = new RabbitMessageWorker(
            WorkerLog,
            configuration,
            new RabbitMqService(NullLogger<RabbitMqService>.Instance, configuration),
            Dispatcher,
            Provider.GetRequiredService<ActivitySource>(),
            Mock.Of<IDelegationGrantStore>(),
            Mock.Of<IDelegatedTokenProvider>());
        await _worker.StartAsync(CancellationToken.None);
    }

    /// <summary>Messages Genesis's worker took off a queue and finished (acked or nacked).</summary>
    public int Handled => WorkerLog.Entries.Count(e =>
        e.Message.StartsWith("Message processed successfully", StringComparison.Ordinal)
        || e.Message.StartsWith("Error while processing message", StringComparison.Ordinal));

    public async ValueTask DisposeAsync()
    {
        if (_worker is not null)
        {
            await _worker.StopAsync(CancellationToken.None);
            _worker.Dispose();
        }

        await Provider.DisposeAsync();
        _redis.Dispose();
        _built.Dispose();
    }

    private static void FakeMissingGenesisServices(IServiceCollection services, Type root)
    {
        const string prefix = "Unable to resolve service for type '";
        var faked = new List<Type>();
        for (var attempt = 0; attempt < 80; attempt++)
        {
            using var provider = services.BuildServiceProvider();
            try
            {
                provider.GetRequiredService(root);
                return;
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith(prefix, StringComparison.Ordinal))
            {
                var name = ex.Message[prefix.Length..];
                name = name[..name.IndexOf('\'', StringComparison.Ordinal)];
                var missing = AppDomain.CurrentDomain.GetAssemblies().SelectMany(Types).FirstOrDefault(t => t.ToString() == name);
                if (missing is null || !missing.IsInterface || faked.Contains(missing) || missing.Assembly.GetName().Name != "Blocks.Genesis")
                {
                    throw;
                }

                faked.Add(missing);
                var mock = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(missing))!;
                mock.DefaultValue = DefaultValue.Mock;
                services.AddSingleton(missing, mock.Object);
            }
        }

        throw new InvalidOperationException("Too many missing services faked: " + string.Join(", ", faked));
    }

    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }

    /// <summary>Collects warnings and errors from every logger of the replica.</summary>
    internal sealed class ErrorLog : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _entries = new();

        public IReadOnlyCollection<string> Entries => _entries;

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

        public void Dispose()
        {
        }

        public override string ToString() => string.Join(Environment.NewLine, _entries);

        private sealed class Logger(string category, ConcurrentQueue<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                {
                    entries.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception?.GetType().Name} {exception?.Message}");
                }
            }
        }
    }
}
