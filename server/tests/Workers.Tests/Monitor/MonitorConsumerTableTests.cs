using Blocks.Distributed;
using Blocks.Genesis;
using Blocks.Hosting.Background;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monitor.DomainService.Health;
using Monitor.DomainService.Shared.Entity;
using Monitor.Worker;
using Monitor.Worker.Consumers;
using Moq;

namespace Workers.Tests.MonitorHost;

/// <summary>Monitor.Worker equals the old monitor worker: its one consumer and queue (§9.1), its Genesis name; and runs its loops only under the lease.</summary>
public class MonitorConsumerTableTests
{
    public const string Queue = "blocks_alert_monitor_config_update_listener";

    private const string Rabbit = "amqp://guest:guest@localhost:5672";
    private const string Azure = "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y";

    [Fact]
    public void Genesis_service_name_is_the_composed_workers()
    {
        // The part runs in the composed worker now (design §5): one name for the process.
        global::Worker.Program.ServiceName.Should().Be("blocks-os-net-react-worker");
    }

    [Fact]
    public void Consumer_table_is_the_one_consumer_of_the_old_worker()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "monitor");

        var routes = new RoutingTable(built.Services).Routes;

        routes.Keys.Should().BeEquivalentTo([nameof(MonitorConfigurationUpdateQueue)]);
    }

    [Fact]
    public void RabbitMq_binds_exactly_the_config_update_queue()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit, modules: "monitor");
        var config = built.MessageConfiguration;

        config.AzureServiceBusConfiguration.Should().BeNull();
        config.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName).Should().Equal(Queue);
    }

    [Fact]
    public void AzureServiceBus_binds_exactly_the_config_update_queue()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Azure, modules: "monitor");
        var config = built.MessageConfiguration;

        config.RabbitMqConfiguration.Should().BeNull();
        config.AzureServiceBusConfiguration!.Queues.Should().Equal(Queue);
        config.AzureServiceBusConfiguration.Topics.Should().BeEmpty();
    }

    [Fact]
    public void Hosted_services_are_exactly_the_periodic_ping_and_the_leader_service()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "monitor");

        // No unleased loop: neither the old MonitorSchedulerBackgroundWorker nor HealthCheckBackgroundWorker.
        built.HostedServiceTypes.Should().Equal(typeof(PeriodicPingBackgroundService), typeof(MonitorLeaderService));
    }

    [Fact]
    public void Heartbeats_and_the_lease_are_shared_through_Redis()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "monitor");

        built.Services.Should().Contain(d => d.ServiceType == typeof(IHeartbeatStore) && d.ImplementationType == typeof(RedisHeartbeatStore));
        built.Services.Should().ContainSingle(d => d.ServiceType == typeof(IHeartbeatStore));
        built.Services.Should().Contain(d => d.ServiceType == typeof(ILeaderLease) && d.ImplementationType == typeof(RedisLeaderLease));
        built.Services.Should().Contain(d => d.ServiceType == typeof(IClusterSignal) && d.ImplementationType == typeof(RedisClusterSignal));
    }

    [Fact]
    public void Every_consumer_and_the_leader_service_resolve_from_the_hosts_registrations()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "monitor");

        var services = new ServiceCollection();
        foreach (var descriptor in built.Services.Where(d => d.ServiceType != typeof(IHostedService)))
        {
            ((ICollection<ServiceDescriptor>)services).Add(descriptor);
        }

        // What Genesis ConfigureWorker provides, faked.
        services.AddSingleton<IBlocksSecret>(built.Secret);
        services.AddSingleton(new System.Diagnostics.ActivitySource("Workers.Tests"));
        services.AddSingleton(new Mock<ICacheClient> { DefaultValue = DefaultValue.Mock }.Object);
        services.AddSingleton(new Mock<IDbContextProvider> { DefaultValue = DefaultValue.Mock }.Object);
        services.AddSingleton(Mock.Of<IMessageClient>());
        services.AddSingleton(Mock.Of<IHttpService>());
        services.AddSingleton(Mock.Of<ICryptoService>());
        services.AddSingleton(Mock.Of<ITenants>());
        services.AddSingleton(new Mock<IKeyValueStore> { DefaultValue = DefaultValue.Mock }.Object);
        services.AddSingleton<MonitorLeaderService>();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = false, ValidateScopes = true });
        // The type's router, and behind it the old consumer for every monitor queue.
        provider.GetRequiredService<IConsumer<MonitorConfigurationUpdateQueue>>().Should().BeOfType<global::Worker.Routing.QueueRouter<MonitorConfigurationUpdateQueue>>();
        built.RoutedHandlers[nameof(MonitorConfigurationUpdateQueue)].Values.Distinct().Should().Equal(typeof(MonitorConfigurationUpdateConsumer));
        provider.GetRequiredService<MonitorConfigurationUpdateConsumer>().Should().NotBeNull();
        provider.GetRequiredService<MonitorLeaderService>().Should().NotBeNull();
    }
}
