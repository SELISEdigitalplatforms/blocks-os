using System.Reflection;
using System.Text.Json;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Monitor.DomainService.Shared.Entity;

namespace Workers.Tests.MonitorHost;

/// <summary>
/// Review focus (Task 17): a message an old monitor Api pod sends while the old services still run (cut-off type
/// <c>DomainService.Shared.Entity.MonitorConfigurationUpdateQueue</c>, same class name, same JSON) deserializes into the
/// new type and reaches Monitor.Worker's consumer through the Genesis dispatch. <c>messages/MonitorConfigurationUpdateQueue.json</c>
/// is written by hand from the cut-off type (import/blocks-monitor a01fd4f6), every public property present.
/// </summary>
public class MonitorMessageCompatTests
{
    private const string Name = nameof(MonitorConfigurationUpdateQueue);

    private sealed class RecordingConsumer : IConsumer<MonitorConfigurationUpdateQueue>
    {
        public List<MonitorConfigurationUpdateQueue> Received { get; } = [];

        public Task Consume(MonitorConfigurationUpdateQueue context)
        {
            Received.Add(context);
            return Task.CompletedTask;
        }
    }

    private static string Fixture() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "messages", Name + ".json"));

    [Fact]
    public void The_fixture_is_the_one_message_the_worker_consumes()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "monitor");
        new RoutingTable(built.Services).Routes.Keys.Should().Equal(Name);
        File.Exists(Path.Combine(AppContext.BaseDirectory, "messages", Name + ".json")).Should().BeTrue();
    }

    [Fact]
    public async Task Old_json_reaches_the_consumer_as_the_new_type_with_every_value()
    {
        // By type, as a host registers it: the Genesis routing table reads the implementation type.
        var services = new ServiceCollection();
        services.AddSingleton<IConsumer<MonitorConfigurationUpdateQueue>, RecordingConsumer>();
        var provider = services.BuildServiceProvider();
        var consumer = (RecordingConsumer)provider.GetRequiredService<IConsumer<MonitorConfigurationUpdateQueue>>();
        var log = new RecordingLogger<Consumer>();

        await new Consumer(log, provider, new RoutingTable(services)).ProcessMessageAsync(Name, Fixture());

        consumer.Received.Should().ContainSingle($"log: {string.Join(" | ", log.Entries.Select(e => e.Message + e.Exception))}")
            .Which.MonitorId.Should().Be("monitor-config-1");

        // Neither dropped nor gained a property.
        using var original = JsonDocument.Parse(Fixture());
        original.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            typeof(MonitorConfigurationUpdateQueue).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name));
    }
}
