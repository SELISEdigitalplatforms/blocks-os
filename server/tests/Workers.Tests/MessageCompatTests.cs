using System.Reflection;
using System.Text.Json;
using Blocks.Genesis;
using Configuration.DomainService.Mail.Template;
using Configuration.DomainService.Notification.Propagation;
using Configuration.DomainService.Webhooks;
using FluentAssertions;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Dtos;
using Identifier.DomainService.Shared.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Workers.Tests;

/// <summary>
/// An old Api pod (cut-off types) may still send while the old services run: same type name, same JSON. Each
/// <c>messages/&lt;Type&gt;.json</c> was serialized with the cut-off type; it must deserialize into the new type and
/// reach the consumer registered for it, through the Genesis consumer dispatch.
/// </summary>
public class MessageCompatTests
{
    private static readonly Dictionary<string, Type> OsMessages = new[]
    {
        typeof(Tenant), typeof(DisableDomainBindingRequest), typeof(RestoreProjectRequest), typeof(ConfigureDomainRequest),
        typeof(UpdateResourceUsageCommand_Identifier), typeof(CreateUserByEmailPostEvent), typeof(MigrationCompletionEvent),
        typeof(BuiltInNotificationConfigurationChangedEvent), typeof(EmailTemplateCopyCommand), typeof(EmailTemplateDeleteCommand),
        typeof(BlocksAction), typeof(WebhookFanOutRetry), typeof(WebhookDeliveryJob),
    }.ToDictionary(t => t.Name);

    public static TheoryData<string> Os => new(OsMessages.Keys);

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "messages", name + ".json"));

    private sealed class RecordingConsumer<T> : IConsumer<T>
    {
        public List<T> Received { get; } = [];

        public Task Consume(T context)
        {
            Received.Add(context);
            return Task.CompletedTask;
        }
    }

    private static async Task<object> DeliverAsync(string name)
    {
        var type = OsMessages[name];
        var recording = typeof(RecordingConsumer<>).MakeGenericType(type);
        var services = new ServiceCollection();
        services.AddSingleton(typeof(IConsumer<>).MakeGenericType(type), recording);
        var provider = services.BuildServiceProvider();
        var consumer = provider.GetRequiredService(typeof(IConsumer<>).MakeGenericType(type));

        var log = new RecordingLogger<Consumer>();
        var dispatcher = new Consumer(log, provider, new RoutingTable(services));
        await dispatcher.ProcessMessageAsync(name, Fixture(name));

        var received = (System.Collections.IList)consumer.GetType().GetProperty("Received")!.GetValue(consumer)!;
        received.Count.Should().Be(1, $"{name} must reach its consumer once; log: {string.Join(" | ", log.Entries.Select(e => e.Message + e.Exception))}");
        return received[0]!;
    }

    [Fact]
    public void Every_os_consumer_message_has_a_fixture()
    {
        var fixtures = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "messages"), "*.json")
            .Select(Path.GetFileNameWithoutExtension);

        fixtures.Should().Contain(OsHost.ConsumerTableTests.ConsumedMessages);
        OsMessages.Keys.Should().BeEquivalentTo(OsHost.ConsumerTableTests.ConsumedMessages);
    }

    [Theory]
    [MemberData(nameof(Os))]
    public async Task Old_json_reaches_the_consumer_as_the_new_type(string name)
    {
        var payload = await DeliverAsync(name);

        payload.Should().BeOfType(OsMessages[name]);
    }

    [Theory]
    [MemberData(nameof(Os))]
    public async Task Old_json_keeps_every_value(string name)
    {
        var payload = await DeliverAsync(name);

        using var original = JsonDocument.Parse(Fixture(name));
        using var roundTripped = JsonDocument.Parse(JsonSerializer.Serialize(payload, OsMessages[name]));

        // The new type has neither dropped nor gained a property.
        var typeProperties = OsMessages[name].GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name);
        var fixtureProperties = original.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        typeProperties.Should().Contain(fixtureProperties);
        if (!OsMessages[name].Namespace!.StartsWith("Blocks.Genesis", StringComparison.Ordinal))
        {
            // Our own types: the fixture covers every property (Genesis types have computed extras).
            fixtureProperties.Should().BeEquivalentTo(typeProperties);
        }

        foreach (var property in original.RootElement.EnumerateObject()
                     .Where(p => p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
        {
            var actual = roundTripped.RootElement.GetProperty(property.Name);
            actual.ValueKind.Should().Be(property.Value.ValueKind, $"{name}.{property.Name}");
            (property.Value.ValueKind == JsonValueKind.String ? actual.GetString() : actual.GetRawText())
                .Should().Be(property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.GetRawText(), $"{name}.{property.Name}");
        }
    }
}
