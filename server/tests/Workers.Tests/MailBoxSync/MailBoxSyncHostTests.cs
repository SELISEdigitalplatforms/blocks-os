using System.Reflection;
using Blocks.Distributed;
using Blocks.Genesis;
using FluentAssertions;
using Mail.DomainService.MailboxSync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using Workflow.DomainService.Utils;

namespace Workers.Tests.MailBoxSyncHost;

/// <summary>
/// The mailboxsync part of the composed worker equals the old MailBoxSyncService minus its HTTP endpoint: same message
/// configuration (it only sends), no consumer, and the poller as its one hosted service of its own.
/// </summary>
public class MailBoxSyncHostTests
{
    private static readonly BlocksSecret Rabbit = new() { MessageConnectionString = "amqp://guest:guest@localhost:5672" };
    private static readonly BlocksSecret Azure = new() { MessageConnectionString = "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y" };

    [Fact]
    public void Genesis_service_name_is_the_composed_workers()
    {
        // The part runs in the composed worker now (design §5): one name for the process.
        global::Worker.Program.ServiceName.Should().Be("blocks-os-net-react-worker");
    }

    /// <summary>
    /// The old service used Genesis <c>ConfigureServices</c>, not <c>ConfigureWorker</c>, so no message worker took logic's
    /// queues. In the composed worker, run alone, every subscription it binds is declare-only: RabbitMQ consumes none.
    /// </summary>
    [Fact]
    public void Alone_it_only_declares_its_queues_so_no_message_worker_takes_logic_queues()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit.MessageConnectionString, modules: "mailboxsync");

        built.MessageConfiguration.RabbitMqConfiguration!.ConsumerSubscriptions.Should().OnlyContain(s => s.IsDeclareOnly);
    }

    [Fact]
    public void Registers_no_consumer()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "mailboxsync");

        new RoutingTable(built.Services).Routes.Should().BeEmpty();
        built.Services.Should().NotContain(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IConsumer<>));
    }

    [Theory]
    [InlineData("rabbit")]
    [InlineData("azure")]
    public void Message_configuration_is_the_old_services(string broker)
    {
        var secret = broker == "rabbit" ? Rabbit : Azure;
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: secret.MessageConnectionString, modules: "mailboxsync");
        var expected = LogicConstants.GetMessageConfiguration(secret.MessageConnectionString);
        var actual = built.MessageConfiguration;

        if (broker == "rabbit")
        {
            actual.AzureServiceBusConfiguration.Should().BeNull();
            actual.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName)
                .Should().Equal(expected.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName));
        }
        else
        {
            // The part still lists the old service's queues and topic, but only to declare them: on Service Bus the merge
            // leaves out what no selected part consumes (Genesis would start a processor on each), so alone it binds none.
            var part = new MailBoxSync.Worker.MailBoxSyncWorkerPart().CreateMessageConfiguration(secret);
            part.AzureServiceBusConfiguration!.Queues.Should().Equal(expected.AzureServiceBusConfiguration!.Queues);
            part.AzureServiceBusConfiguration.Topics.Should().Equal(expected.AzureServiceBusConfiguration.Topics);
            actual.RabbitMqConfiguration.Should().BeNull();
            actual.AzureServiceBusConfiguration!.Queues.Should().BeEmpty();
            actual.AzureServiceBusConfiguration.Topics.Should().BeEmpty();
        }
    }

    [Fact]
    public void Hosted_services_are_exactly_the_poller_and_the_notification_worker()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "mailboxsync");

        // NotificationWorker comes from AddBlocksNotifications (Genesis), as in the old host.
        built.HostedServiceTypes.Select(t => t!.FullName).Should()
            .BeEquivalentTo([typeof(MailBoxSyncPoller).FullName, "Blocks.Genesis.Notifications.NotificationWorker"]);
    }

    [Fact]
    public void The_poller_resolves_from_the_hosts_registrations_with_the_redis_lock_and_the_index()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "mailboxsync");

        // What Genesis ConfigureServices provides is faked on demand (interfaces only); the host's own registrations
        // must be enough for everything else.
        var services = new ServiceCollection();
        foreach (var descriptor in built.Services)
        {
            ((ICollection<ServiceDescriptor>)services).Add(descriptor);
        }

        services.AddSingleton<IBlocksSecret>(built.Secret);
        services.AddSingleton(new System.Diagnostics.ActivitySource("Workers.Tests"));

        var hosted = (List<object>)ResolveFakingMissing(services, typeof(IEnumerable<IHostedService>));
        hosted.OfType<MailBoxSyncPoller>().Should().ContainSingle();
        ResolveFakingMissing(services, typeof(IDistributedLock)).Should().BeOfType<RedisDistributedLock>();
        ResolveFakingMissing(services, typeof(IInboundMailIndex)).Should().BeOfType<InboundMailIndex>();
    }

    private static object ResolveFakingMissing(IServiceCollection services, Type serviceType)
    {
        const string prefix = "Unable to resolve service for type '";
        var faked = new List<Type>();
        for (var attempt = 0; attempt < 80; attempt++)
        {
            using var provider = services.BuildServiceProvider();
            try
            {
                var resolved = provider.GetRequiredService(serviceType);
                if (resolved is System.Collections.IEnumerable sequence)
                {
                    // Materialise inside the provider's lifetime, so every element is constructed now.
                    return sequence.Cast<object>().ToList();
                }

                return resolved;
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith(prefix, StringComparison.Ordinal))
            {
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
