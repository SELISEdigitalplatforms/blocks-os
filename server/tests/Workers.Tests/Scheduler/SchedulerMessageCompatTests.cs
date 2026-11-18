using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Scheduler.DomainService.Consumers;
using Scheduler.DomainService.Events;
using Scheduler.DomainService.Services;

namespace Workers.Tests.SchedulerHost;

/// <summary>
/// An old Api pod (cut-off types) may still send registry events while the old services run: same type name, same
/// JSON. Each <c>messages/&lt;Type&gt;.json</c> (written from the cut-off types, logic cc53d938) goes through the Genesis
/// consumer dispatch to the real consumer, which applies that schedule.
/// </summary>
public class SchedulerMessageCompatTests
{
    private sealed class RecordingRegistry : IScheduleJobRegistry
    {
        public List<(string TenantId, string ScheduleId)> Applied { get; } = [];

        public Task ApplyScheduleAsync(string tenantId, string scheduleId, CancellationToken cancellationToken)
        {
            Applied.Add((tenantId, scheduleId));
            return Task.CompletedTask;
        }

        public Task RegisterAllAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ApplyManyAsync(IReadOnlyCollection<ScheduleRef> schedules, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Theory]
    [InlineData("ScheduleJobUpsertedEvent", "3f2b9c1e-7a44-4d6e-9b1a-5c0d8e7f6a21", "7C1F2A3B4D5E4F60A1B2C3D4E5F60718")]
    [InlineData("ScheduleJobDeletedEvent", "a0e4c6d2-1b3f-4a5c-8d7e-9f0a1b2c3d4e", "0A1B2C3D4E5F40718293A4B5C6D7E8F9")]
    public async Task Old_json_reaches_the_consumer_and_applies_that_schedule(string type, string itemId, string tenantId)
    {
        var registry = new RecordingRegistry();
        var services = new ServiceCollection();
        services.AddSingleton<IScheduleJobRegistry>(registry);
        services.AddSingleton<IConsumer<ScheduleJobUpsertedEvent>, ScheduleJobUpsertedConsumer>();
        services.AddSingleton<IConsumer<ScheduleJobDeletedEvent>, ScheduleJobDeletedConsumer>();
        var provider = services.BuildServiceProvider();
        var log = new RecordingLogger<Consumer>();

        await new Consumer(log, provider, new RoutingTable(services))
            .ProcessMessageAsync(type, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "messages", type + ".json")));

        registry.Applied.Should().Equal([(tenantId, itemId)], string.Join(" | ", log.Entries.Select(e => e.Message + e.Exception)));
    }
}
