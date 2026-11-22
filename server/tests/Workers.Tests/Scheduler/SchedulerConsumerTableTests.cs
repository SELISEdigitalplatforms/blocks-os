using System.Reflection;
using Blocks.Distributed;
using Blocks.Genesis;
using FluentAssertions;
using Hangfire;
using Hangfire.Mongo;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Moq;
using Scheduler.DomainService.Services;

namespace Workers.Tests.SchedulerHost;

/// <summary>
/// Scheduler.Worker equals the old logic scheduler worker: its two registry consumers, its one queue verbatim
/// (<c>blcoks_logic_scheduler_job_registry_listener</c>, one message at a time), its hosted services and its Genesis
/// name; plus the shared Hangfire storage and the Redis lock (design §9.2).
/// </summary>
[Collection(SchedulerCollection.Name)]
public class SchedulerConsumerTableTests
{
    public static readonly string[] ConsumedMessages = ["ScheduleJobUpsertedEvent", "ScheduleJobDeletedEvent"];

    private const string Queue = "blcoks_logic_scheduler_job_registry_listener";
    private const string Rabbit = "amqp://guest:guest@localhost:5672";
    private const string Azure = "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y";

    [Fact]
    public void Genesis_service_name_is_the_composed_workers()
    {
        // The part runs in the composed worker now (design §5): one name for the process.
        global::Worker.Program.ServiceName.Should().Be("blocks-os-net-react-worker");
    }

    [Fact]
    public void Consumer_table_is_the_two_registry_consumers()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "scheduler");

        new RoutingTable(built.Services).Routes.Keys.Should().BeEquivalentTo(ConsumedMessages);
    }

    [Fact]
    public void RabbitMq_binds_exactly_the_registry_queue_one_message_at_a_time()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit, modules: "scheduler");
        var config = built.MessageConfiguration;

        config.AzureServiceBusConfiguration.Should().BeNull();
        var subscription = config.RabbitMqConfiguration!.ConsumerSubscriptions.Should().ContainSingle().Subject;
        subscription.QueueName.Should().Be(Queue);
        subscription.ParallelProcessing.Should().BeFalse();
    }

    [Fact]
    public void AzureServiceBus_binds_exactly_the_registry_queue_one_message_at_a_time()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Azure, modules: "scheduler");
        var config = built.MessageConfiguration;

        config.RabbitMqConfiguration.Should().BeNull();
        config.AzureServiceBusConfiguration!.Queues.Should().Equal(Queue);
        config.AzureServiceBusConfiguration.Topics.Should().BeEmpty();
        config.AzureServiceBusConfiguration.MaxConcurrentCalls.Should().Be(1);
    }

    [Fact]
    public void Hosted_services_are_the_hangfire_server_the_reseed_the_reconcile_and_the_notification_worker()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "scheduler");

        // As in the old host (AddHangfireServer, the startup reseed, NotificationWorker from AddBlocksNotifications), plus
        // the leader-only periodic reconcile.
        // AddHangfireServer registers its hosted service through a factory: its type is the factory's return type.
        // The composed worker's SourceQueueCheck belongs to no part (RouterTests checks it).
        built.Services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType != typeof(global::Worker.Routing.SourceQueueCheck))
            .Select(d => (d.ImplementationType ?? d.ImplementationFactory?.Method.ReturnType)!.FullName)
            .Should().BeEquivalentTo(
            "Hangfire.BackgroundJobServerHostedService",
            typeof(SchedulerReseedHostedService).FullName,
            typeof(SchedulerReconcileHostedService).FullName,
            "Blocks.Genesis.Notifications.NotificationWorker");
    }

    /// <summary>
    /// Built from the host's own registrations (Genesis's are faked on demand, interfaces only): every consumer
    /// resolves, the registry gets the Redis lock, and Hangfire's storage is Mongo in <c>blocks_logic_scheduler</c>
    /// on the secret's cluster (here the test mongod).
    /// </summary>
    [Fact]
    public void Every_consumer_resolves_on_shared_mongo_storage_and_the_redis_lock()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "scheduler");
        var services = new ServiceCollection();
        foreach (var descriptor in built.Services.Where(d => d.ServiceType != typeof(IHostedService)))
        {
            ((ICollection<ServiceDescriptor>)services).Add(descriptor);
        }

        services.AddSingleton<IBlocksSecret>(built.Secret);
        services.AddSingleton(new System.Diagnostics.ActivitySource("Workers.Tests"));

        var client = new MongoClient(MongoIntegrationFixture.ConnectionString);
        try
        {
            var consumerTypes = built.Services
                .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IConsumer<>))
                .Select(d => d.ServiceType)
                .ToList();
            consumerTypes.Should().HaveCount(2);
            foreach (var consumerType in consumerTypes)
            {
                ResolveFakingMissing(services, consumerType).Should().NotBeNull(consumerType.ToString());
            }

            using var provider = BuildFakingMissing(services, typeof(IScheduleJobRegistry));
            provider.GetRequiredService<IDistributedLock>().Should().BeOfType<RedisDistributedLock>();
            provider.GetRequiredService<JobStorage>().Should().BeOfType<MongoStorage>();
            GlobalJobFilters.Filters.Select(f => f.Instance).OfType<OccurrenceGuardFilter>()
                .Should().NotBeEmpty("every fire claims its occurrence first (one per provider; this test builds several)");
            client.ListDatabaseNames().ToList().Should().Contain("blocks_logic_scheduler");
            client.GetDatabase("blocks_logic_scheduler").ListCollectionNames().ToList()
                .Should().OnlyContain(name => name.StartsWith("hangfire.", StringComparison.Ordinal));
        }
        finally
        {
            client.DropDatabase("blocks_logic_scheduler");
            // Resolving Hangfire through Hangfire.AspNetCore set its process-wide log provider and activator to this
            // provider, now disposed; the other tests in this process use Hangfire directly.
            Hangfire.Logging.LogProvider.SetCurrentLogProvider(null);
            JobActivator.Current = new JobActivator();
            GlobalJobFilters.Filters.Remove(typeof(OccurrenceGuardFilter));
        }
    }

    private static object ResolveFakingMissing(IServiceCollection services, Type serviceType)
    {
        using var provider = BuildFakingMissing(services, serviceType);
        return provider.GetRequiredService(serviceType);
    }

    /// <summary>A provider in which <paramref name="serviceType"/> resolves, with missing interfaces faked (Moq).</summary>
    private static ServiceProvider BuildFakingMissing(IServiceCollection services, Type serviceType)
    {
        const string prefix = "Unable to resolve service for type '";
        var faked = new List<Type>();
        for (var attempt = 0; attempt < 80; attempt++)
        {
            var provider = services.BuildServiceProvider();
            try
            {
                provider.GetRequiredService(serviceType);
                return provider;
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith(prefix, StringComparison.Ordinal))
            {
                provider.Dispose();
                var name = ex.Message[prefix.Length..];
                name = name[..name.IndexOf('\'', StringComparison.Ordinal)];
                var missing = AppDomain.CurrentDomain.GetAssemblies()
                    .SelectMany(Types)
                    .FirstOrDefault(t => t.ToString() == name);
                if (missing is null || !missing.IsInterface || faked.Contains(missing))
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
}
