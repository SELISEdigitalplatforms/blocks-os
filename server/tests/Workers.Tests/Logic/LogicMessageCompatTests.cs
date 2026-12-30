using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using FluentAssertions;
using Mail.DomainService.Mails;
using Microsoft.Extensions.DependencyInjection;
using Scheduler.DomainService.Models;
using Workflow.DomainService.Events;
using Workflow.DomainService.Nodes.TriggerDataV1;

namespace Workers.Tests.LogicHost;

/// <summary>
/// Review focus (Task 21): a message an old logic Api, Worker or MailBoxSyncService pod sends while the old services still
/// run (cut-off type, same class name, same JSON) deserializes into the new type and reaches Logic.Worker's consumer
/// through the Genesis dispatch, with every value kept. <c>messages/logic/&lt;Type&gt;.json</c> was serialized by the
/// cut-off types (see messages/logic/README.txt).
/// </summary>
public class LogicMessageCompatTests
{
    private static readonly Dictionary<string, Type> Messages = new[]
    {
        typeof(SendMail), typeof(AddExcuationNodeEvent), typeof(WorkflowImportEvent), typeof(DataChangeEvent),
        typeof(BlocksAction), typeof(EmailTriggerEvent), typeof(PublishScheduleCommand), typeof(ErrorTriggerEvent),
        typeof(PushRequested),
        // New (story #258), no old sender: the fixture keeps the job message's JSON (the id only) honest.
        typeof(Blocks.DataTransfer.Jobs.DataTransferJobMessage),
    }.ToDictionary(t => t.Name);

    public static TheoryData<string> Names => new([.. Messages.Keys]);

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "messages", "logic", name + ".json");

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
        var type = Messages[name];
        var consumerType = typeof(IConsumer<>).MakeGenericType(type);
        var services = new ServiceCollection();
        // By type, as a host registers it: the Genesis routing table reads the implementation type.
        services.AddSingleton(consumerType, typeof(RecordingConsumer<>).MakeGenericType(type));
        using var provider = services.BuildServiceProvider();
        var consumer = provider.GetRequiredService(consumerType);

        var log = new RecordingLogger<Consumer>();
        await new Consumer(log, provider, new RoutingTable(services)).ProcessMessageAsync(name, await File.ReadAllTextAsync(FixturePath(name)));

        var received = (System.Collections.IList)consumer.GetType().GetProperty("Received")!.GetValue(consumer)!;
        received.Count.Should().Be(1, $"{name} must reach its consumer once; log: {string.Join(" | ", log.Entries.Select(e => e.Message + e.Exception))}");
        return received[0]!;
    }

    [Fact]
    public void Every_consumed_message_has_a_fixture_and_only_those()
    {
        Messages.Keys.Should().BeEquivalentTo(LogicConsumerTableTests.Consumers.Keys);
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "messages", "logic"), "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Should().BeEquivalentTo(Messages.Keys);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task Old_json_reaches_the_consumer_as_the_new_type(string name)
    {
        var payload = await DeliverAsync(name);

        payload.Should().BeOfType(Messages[name]);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task Old_json_keeps_every_value(string name)
    {
        var payload = await DeliverAsync(name);

        // Serialized back the way Genesis sends it, the new type writes exactly the old JSON: no property dropped, added,
        // renamed or retyped, nested objects and enums included.
        var original = JsonNode.Parse(await File.ReadAllTextAsync(FixturePath(name)));
        var roundTripped = JsonNode.Parse(JsonSerializer.Serialize(payload, Messages[name]));
        DropAddedNullProperties(name, roundTripped);
        JsonNode.DeepEquals(original, roundTripped).Should().BeTrue(
            $"{name}: expected {original!.ToJsonString()} but the new type wrote {roundTripped!.ToJsonString()}");
    }

    /// <summary>
    /// Nullable properties a Genesis type gained after the cut-off. An old body has none of them, so the new type
    /// writes them as null; only these, and only when null, are left out of the comparison.
    /// </summary>
    private static readonly Dictionary<string, (string Parent, string[] Properties)> AddedSinceCutOff = new()
    {
        // SeliseBlocks.Genesis.OS 4.7.1 (#378): the mail attempt fields of MailBoxEntity.
        ["EmailTriggerEvent"] = ("Mail", ["MailId", "Purpose", "Language", "Provider", "FailureCode", "CorrelationId", "IsTestMail"]),
    };

    private static void DropAddedNullProperties(string name, JsonNode? roundTripped)
    {
        if (!AddedSinceCutOff.TryGetValue(name, out var added) || roundTripped?[added.Parent] is not JsonObject parent)
        {
            return;
        }

        foreach (var property in added.Properties)
        {
            if (parent.TryGetPropertyValue(property, out var value) && value is null)
            {
                parent.Remove(property);
            }
        }
    }

    [Fact]
    public async Task A_SendMail_naming_an_organization_reaches_the_consumer_with_it()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(IConsumer<SendMail>), typeof(RecordingConsumer<SendMail>));
        using var provider = services.BuildServiceProvider();
        var consumer = (RecordingConsumer<SendMail>)provider.GetRequiredService<IConsumer<SendMail>>();
        var json = """{"To":["a@app.test"],"Purpose":"Welcome","Language":"en-US","OrganizationId":"org-a","CorrelationId":"job:0"}""";

        await new Consumer(new RecordingLogger<Consumer>(), provider, new RoutingTable(services)).ProcessMessageAsync(nameof(SendMail), json);

        consumer.Received.Should().ContainSingle().Which.OrganizationId.Should().Be("org-a");
    }

    [Fact]
    public async Task A_BlocksAction_from_an_old_pod_keeps_the_event_id_the_dedupe_keys_on()
    {
        var action = (BlocksAction)await DeliverAsync(nameof(BlocksAction));

        action.Id.Should().Be("value-Id");
        action.Action.Should().Be("value-Action");
        action.DataJson.Should().Be("value-DataJson");
    }
}
