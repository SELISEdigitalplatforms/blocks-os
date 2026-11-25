using System.Reflection;
using System.Text.Json;
using Blocks.Genesis;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Storage.DomainService.Storage;

namespace Workers.Tests.DataHost;

/// <summary>
/// An old Api pod (cut-off types) may still send while the old services run: same type name, same JSON. Each
/// <c>messages/&lt;Type&gt;.json</c> was written from the cut-off type; it must deserialize into the new type and reach
/// the consumer registered for it, through the Genesis consumer dispatch (the same path the os worker's messages take).
/// </summary>
public class DataMessageCompatTests
{
    private static readonly Dictionary<string, Type> Messages = new[]
    {
        typeof(SchemaExportEvent), typeof(SchemaImportEvent), typeof(CreateDefaultDirectoryEvent),
    }.ToDictionary(t => t.Name);

    public static TheoryData<string> Keys => new([.. Messages.Keys, "SchemaExportEvent.minimal", "SchemaExportEvent.schemanames"]);

    /// <summary>
    /// Optional properties added to a type after the cut-off. The cut-off fixtures stay as they were (an old Api pod
    /// never sends these); a new body with them has its own fixture.
    /// </summary>
    private static readonly Dictionary<string, string[]> AddedSinceCutOff = new()
    {
        [nameof(SchemaExportEvent)] = [nameof(SchemaExportEvent.SchemaNames)],   // #97: export of selected schemas
    };

    private static string TypeName(string key) => key.Split('.')[0];

    private static string Fixture(string key) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "messages", key + ".json"));

    private sealed class RecordingConsumer<T> : IConsumer<T>
    {
        public List<T> Received { get; } = [];

        public Task Consume(T context)
        {
            Received.Add(context);
            return Task.CompletedTask;
        }
    }

    private static async Task<object> DeliverAsync(string key)
    {
        var name = TypeName(key);
        var type = Messages[name];
        var services = new ServiceCollection();
        services.AddSingleton(typeof(IConsumer<>).MakeGenericType(type), typeof(RecordingConsumer<>).MakeGenericType(type));
        var provider = services.BuildServiceProvider();
        var consumer = provider.GetRequiredService(typeof(IConsumer<>).MakeGenericType(type));

        var log = new RecordingLogger<Consumer>();
        var dispatcher = new Consumer(log, provider, new RoutingTable(services));
        await dispatcher.ProcessMessageAsync(name, Fixture(key));

        var received = (System.Collections.IList)consumer.GetType().GetProperty("Received")!.GetValue(consumer)!;
        received.Count.Should().Be(1, $"{name} must reach its consumer once; log: {string.Join(" | ", log.Entries.Select(e => e.Message + e.Exception))}");
        return received[0]!;
    }

    [Fact]
    public void Every_data_consumer_message_has_a_fixture()
    {
        var fixtures = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "messages"), "*.json")
            .Select(Path.GetFileNameWithoutExtension);

        fixtures.Should().Contain(ConsumerTableTests.ConsumedMessages);
        Messages.Keys.Should().BeEquivalentTo(ConsumerTableTests.ConsumedMessages);
    }

    [Fact]
    public async Task Minimal_body_gets_the_defaults_of_the_missing_properties()
    {
        var export = (SchemaExportEvent)await DeliverAsync("SchemaExportEvent.minimal");

        export.FileId.Should().Be("file-3");
        export.ProjectKey.Should().Be("project-1");
        export.ExportOption.Should().Be(SchemaExportOption.Schema);
        export.CallerUserId.Should().BeNull();
        export.MessageCoRelationId.Should().BeNull();
    }

    [Fact]
    public async Task Old_export_body_exports_every_schema_and_a_new_one_carries_its_names()
    {
        var old = (SchemaExportEvent)await DeliverAsync(nameof(SchemaExportEvent));
        var selected = (SchemaExportEvent)await DeliverAsync("SchemaExportEvent.schemanames");

        old.SchemaNames.Should().BeNull();
        selected.SchemaNames.Should().Equal("Order", "Customer");
        selected.ExportOption.Should().Be(SchemaExportOption.All);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public async Task Old_json_reaches_the_consumer_as_the_new_type(string key)
    {
        var payload = await DeliverAsync(key);

        payload.Should().BeOfType(Messages[TypeName(key)]);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public async Task Old_json_keeps_every_value(string key)
    {
        var name = TypeName(key);
        var payload = await DeliverAsync(key);

        using var original = JsonDocument.Parse(Fixture(key));
        using var roundTripped = JsonDocument.Parse(JsonSerializer.Serialize(payload, Messages[name]));

        // The new type has neither dropped nor gained a property.
        var typeProperties = Messages[name].GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name);
        var fixtureProperties = original.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        typeProperties.Should().Contain(fixtureProperties);
        if (key == name)
        {
            fixtureProperties.Concat(AddedSinceCutOff.GetValueOrDefault(name, [])).Should().BeEquivalentTo(typeProperties);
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
