using System.Collections.Concurrent;
using System.Diagnostics;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Testcontainers.RabbitMq;
using Worker.Routing;

namespace Workers.Tests.Composition;

/// <summary>
/// The merged worker's routing on a real RabbitMQ with Genesis's own worker, dispatcher and client (4.6.5): one message
/// type taken from two queues, one bound directly and one through a fanout exchange (where the delivery's routing key
/// is empty, not the queue), each reaching the handler of the queue it came from through <see cref="GenesisSourceQueue"/>.
/// </summary>
public sealed class RabbitMqRoutingEndToEndTests : IAsyncLifetime
{
    private const string DirectQueue = "e2e_routing_direct_queue";
    private const string ExchangeQueue = "e2e_routing_exchange_queue";
    private const string Exchange = "e2e_routing_exchange";

    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:3.13-alpine").Build();

    public Task InitializeAsync() => _rabbit.StartAsync();

    public Task DisposeAsync() => _rabbit.DisposeAsync().AsTask();

    [Fact]
    public async Task Each_queue_reaches_the_handler_of_the_part_that_binds_it()
    {
        var direct = new RecordingHandler();
        var viaExchange = new RecordingHandler();
        var configuration = new MessageConfiguration
        {
            Connection = _rabbit.GetConnectionString(),
            RabbitMqConfiguration = new Blocks.Genesis.RabbitMqConfiguration
            {
                ConsumerSubscriptions =
                [
                    ConsumerSubscription.BindToQueue(DirectQueue, 1),
                    ConsumerSubscription.BindToQueueViaExchange(ExchangeQueue, Exchange, 1),
                ],
            },
        };

        var services = new ServiceCollection();
        services.AddLogging();
        var activitySource = new ActivitySource("Workers.Tests.RabbitMqRouting");
        services.AddSingleton(activitySource);
        // As the merged worker registers them (QueueRouting): instances the RoutingTable does not see, one router per type.
        services.AddSingleton(direct);
        services.AddSingleton(new OtherPartHandler(viaExchange));
        services.AddSingleton(new QueueRoutes<RoutedEvent>(
        [
            new(DirectQueue, new QueueRoute("first", typeof(RecordingHandler), typeof(RoutedEvent))),
            new(ExchangeQueue, new QueueRoute("second", typeof(OtherPartHandler), typeof(RoutedEvent))),
        ]));
        services.AddSingleton<ISourceQueue, GenesisSourceQueue>();
        services.AddSingleton<IConsumer<RoutedEvent>, QueueRouter<RoutedEvent>>();
        services.AddSingleton(new RoutingTable(services));
        services.AddSingleton<Consumer>();
        await using var provider = services.BuildServiceProvider();

        using var worker = new RabbitMessageWorker(
            NullLogger<RabbitMessageWorker>.Instance,
            configuration,
            new RabbitMqService(NullLogger<RabbitMqService>.Instance, configuration),
            provider.GetRequiredService<Consumer>(),
            activitySource,
            Mock.Of<IDelegationGrantStore>(),
            Mock.Of<IDelegatedTokenProvider>());
        await worker.StartAsync(CancellationToken.None);
        try
        {
            // The worker declares and binds the queues as it starts consuming.
            await WaitAsync(() => QueueConsumersAsync(DirectQueue, ExchangeQueue));

            var client = new RabbitMessageClient(
                NullLogger<RabbitMessageClient>.Instance,
                new RabbitMqService(NullLogger<RabbitMqService>.Instance, configuration),
                configuration,
                activitySource,
                Mock.Of<IDelegationGrantFactory>());
            await client.SendToConsumerAsync(new ConsumerMessage<RoutedEvent> { ConsumerName = DirectQueue, Payload = new RoutedEvent { Text = "to the queue" } });
            await client.SendToMassConsumerAsync(new ConsumerMessage<RoutedEvent> { ConsumerName = Exchange, Payload = new RoutedEvent { Text = "through the exchange" } });

            await WaitAsync(() => Task.FromResult(direct.Received.Count + viaExchange.Received.Count >= 2));
            direct.Received.Should().Equal(["to the queue"]);
            viaExchange.Received.Should().Equal(["through the exchange"]);
            direct.Queues.Should().Equal([DirectQueue], "Genesis exposes the queue consumed from while the handler runs");
            viaExchange.Queues.Should().Equal([ExchangeQueue], "the queue, not the empty fanout routing key");
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private async Task<bool> QueueConsumersAsync(params string[] queues)
    {
        var factory = new RabbitMQ.Client.ConnectionFactory { Uri = new Uri(_rabbit.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        foreach (var queue in queues)
        {
            await using var channel = await connection.CreateChannelAsync();
            try
            {
                if ((await channel.QueueDeclarePassiveAsync(queue)).ConsumerCount == 0)
                    return false;
            }
            catch (RabbitMQ.Client.Exceptions.OperationInterruptedException)
            {
                return false; // not declared yet
            }
        }

        return true;
    }

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            DateTime.UtcNow.Should().BeBefore(deadline, "the condition should hold within 30 seconds");
            await Task.Delay(100);
        }
    }

    public sealed class RoutedEvent
    {
        public string Text { get; set; } = string.Empty;
    }

    public sealed class RecordingHandler : IConsumer<RoutedEvent>
    {
        public ConcurrentQueue<string> Received { get; } = new();

        public ConcurrentQueue<string?> Queues { get; } = new();

        public Task Consume(RoutedEvent context)
        {
            Queues.Enqueue(MessageContext.Queue);
            Received.Enqueue(context.Text);
            return Task.CompletedTask;
        }
    }

    /// <summary>A second part's handler of the same type (a distinct service type, as two parts' consumers are).</summary>
    public sealed class OtherPartHandler(RecordingHandler inner) : IConsumer<RoutedEvent>
    {
        public Task Consume(RoutedEvent context) => inner.Consume(context);
    }
}
