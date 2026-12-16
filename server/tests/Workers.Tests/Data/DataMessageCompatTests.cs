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
        typeof(SchemaExportEvent), typeof(SchemaImportEvent), typeof(CreateDefaultDirectoryEvent), typeof(SchemaDataExportEvent), typeof(DataImportEvent),
        // Environment migration: the schemas step's transfer job (the Api sends the job id only).
        typeof(Blocks.DataTransfer.Jobs.DataTransferJobMessage),
    }.ToDictionary(t => t.Name);

    public static TheoryData<string> Keys => new([.. Messages.Keys, "SchemaExportEvent.minimal", "SchemaExportEvent.schemanames", "SchemaImportEvent.items"]);

    /// <summary>
    /// Optional properties added to a type after the cut-off. The cut-off fixtures stay as they were (an old Api pod
    /// never sends these); a new body with them has its own fixture.
    /// </summary>
    private static readonly Dictionary<string, string[]> AddedSinceCutOff = new()
    {
        [nameof(SchemaExportEvent)] = [nameof(SchemaExportEvent.SchemaNames)],   // #97: export of selected schemas
        [nameof(SchemaImportEvent)] = [nameof(SchemaImportEvent.ContentHash), nameof(SchemaImportEvent.Items), nameof(SchemaImportEvent.NeverDelete)],   // #99: reviewed import; migration never deletes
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

    [Fact]
    public async Task Data_import_body_as_the_Api_sends_it_reaches_its_consumer_385()
    {
        var import = (DataImportEvent)await DeliverAsync(nameof(DataImportEvent));

        import.Should().BeEquivalentTo(new DataImportEvent
        {
            FileId = "8c1f6a52-2d4e-4f0b-9d55-3e7b1c9a0f11", ProjectKey = "project-1", SchemaName = "Product",
            MessageCoRelationId = "correlation-1", CallerUserId = "user-1", CallerTenantId = "tenant-1",
            CallerOrganizationId = "org-1", CreatedAt = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc),
        });
    }

    [Fact]
    public async Task Data_export_body_as_the_Api_sends_it_reaches_its_consumer_345()
    {
        var export = (SchemaDataExportEvent)await DeliverAsync(nameof(SchemaDataExportEvent));

        export.Should().BeEquivalentTo(new SchemaDataExportEvent
        {
            FileId = "3f2504e0-4f89-41d3-9a0c-0305e82c3301", ProjectKey = "project-1", SchemaName = "Order",
            MessageCoRelationId = "correlation-1", CallerUserId = "user-1", CallerTenantId = "tenant-1",
            CallerOrganizationId = "org-1", CreatedAt = new DateTime(2026, 12, 13, 8, 0, 0, DateTimeKind.Utc),
        });
    }

    [Fact]
    public async Task Old_import_body_has_no_items_so_it_takes_the_legacy_path_C14()
    {
        var old = (SchemaImportEvent)await DeliverAsync(nameof(SchemaImportEvent));

        old.FileId.Should().Be("file-2");
        old.Items.Should().BeNull();
        old.ContentHash.Should().BeNull();
    }

    [Fact]
    public async Task New_import_body_carries_its_items_expected_parts_and_unique_index_ops_C14()
    {
        var reviewed = (SchemaImportEvent)await DeliverAsync("SchemaImportEvent.items");

        reviewed.FileId.Should().Be("file-5");
        reviewed.ContentHash.Should().Be("9c56cc51b374c3ba189210d5b6d4bf57790d351c96c47c02190ecf1e430635ab");
        reviewed.Items.Should().NotBeNull();
        reviewed.Items!.Select(i => i.SchemaName).Should().Equal("Order", "Customer");

        var order = reviewed.Items[0];
        order.ExpectedFingerprint.Should().Be("2c26b46b68ffc68ff99b453c1d30413413422d706483bfa0f98a5e886266e7ae");
        order.ExpectedParts.Schema.Should().Be("fcde2b2edba56bf408601fb721fe9b5c338d10ee429ea04fae5511b68fbf8fb9");
        order.ExpectedParts.Policies.Should().Be("baa5a0964d3320fbc0c6a922140453c8513ea24ab8fd0577034804a967248096");
        order.ExpectedParts.Validations.Should().BeNull();
        order.ExpectedParts.Indexes.Should().BeNull();
        order.UniqueIndexOps.Select(o => (o.FieldName, o.Op, o.IndexName)).Should().Equal(
            ("email", UniqueIndexOp.Create, "email_1"),
            ("phone", UniqueIndexOp.Drop, "phone_1"));

        var customer = reviewed.Items[1];
        customer.ExpectedFingerprint.Should().BeNull();
        customer.ExpectedParts.Schema.Should().BeNull();
        customer.UniqueIndexOps.Should().BeEmpty();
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
