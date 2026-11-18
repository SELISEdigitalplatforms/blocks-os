using System.Text.Json;
using Blocks.Genesis;
using Configuration.DomainService.Mail.Template;
using Configuration.DomainService.Notification.Propagation;
using Configuration.DomainService.Webhooks;
using SchemaExportEvent = DataGateway.DomainService.Models.Events.SchemaExportEvent;
using SchemaImportEvent = DataGateway.DomainService.Models.Events.SchemaImportEvent;
using FluentAssertions;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Dtos;
using Identifier.DomainService.Shared.Entities;
using Localization.DomainService.Services;
using Localization.DomainService.Services.UilmStorage;
using Monitor.DomainService.Shared.Entity;
using Scheduler.DomainService.Events;
using Storage.DomainService.Storage;
using LocalizationEvents = Localization.DomainService.Shared.Events;

namespace Workers.Tests;

/// <summary>
/// The other direction (rollout steps 3b to 4): the new Api publishes while the old workers still consume. Each
/// <c>messages/&lt;Type&gt;.json</c> holds every public property of the cut-off type, as the old consumer reads it. A message
/// the new type serializes must carry every one of those properties, at every level, with the same JSON kind (string,
/// number, boolean, object, array), so the old type's System.Text.Json deserializer fills each member as before. Members
/// the new type may add are ignored by the old deserializer (unknown JSON members are skipped by default). The old
/// assemblies are not in the repository, so the old side is the fixture's shape.
/// </summary>
public sealed class ReverseMessageCompatTests
{
    private static readonly Dictionary<string, Type> Types = new[]
    {
        // os worker
        typeof(Tenant), typeof(DisableDomainBindingRequest), typeof(RestoreProjectRequest), typeof(ConfigureDomainRequest),
        typeof(UpdateResourceUsageCommand_Identifier), typeof(CreateUserByEmailPostEvent), typeof(MigrationCompletionEvent),
        typeof(BuiltInNotificationConfigurationChangedEvent), typeof(EmailTemplateCopyCommand), typeof(EmailTemplateDeleteCommand),
        typeof(BlocksAction), typeof(WebhookFanOutRetry), typeof(WebhookDeliveryJob),
        // localization worker
        typeof(LocalizationEvents.GenerateUilmFilesEvent), typeof(LocalizationEvents.TranslateAllEvent),
        typeof(LocalizationEvents.TranslateBlocksLanguageKeyEvent), typeof(LocalizationEvents.TranslateBlocksLanguageKeysEvent),
        typeof(LocalizationEvents.UilmImportEvent), typeof(LocalizationEvents.UilmExportEvent),
        typeof(LocalizationEvents.EnvironmentDataMigrationEvent), typeof(LocalizationEvents.RecheckGlossaryViolationsEvent),
        typeof(PublishScheduleCommand),
        // data worker, scheduler worker, monitor worker
        typeof(SchemaExportEvent), typeof(SchemaImportEvent), typeof(CreateDefaultDirectoryEvent),
        typeof(ScheduleJobUpsertedEvent), typeof(ScheduleJobDeletedEvent),
        typeof(MonitorConfigurationUpdateQueue),
    }.ToDictionary(t => t.Name);

    public static TheoryData<string> Messages => new([.. Types.Keys]);

    [Fact]
    public void Every_message_fixture_of_a_cut_off_type_is_checked()
    {
        var fixtures = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "messages"), "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !name!.Contains('.'));

        Types.Keys.Should().BeEquivalentTo(fixtures);
    }

    [Theory]
    [MemberData(nameof(Messages))]
    public void A_message_the_new_type_publishes_has_every_member_of_the_old_type_with_the_same_kind(string name)
    {
        var type = Types[name];
        using var old = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "messages", name + ".json")));
        var published = JsonSerializer.Serialize(JsonSerializer.Deserialize(old.RootElement.GetRawText(), type), type);
        using var sent = JsonDocument.Parse(published);

        var missing = new List<string>();
        Compare(old.RootElement, sent.RootElement, name, missing);

        missing.Should().BeEmpty("the old consumer type reads every one of these members");
    }

    private static void Compare(JsonElement old, JsonElement sent, string path, List<string> problems)
    {
        if (old.ValueKind != sent.ValueKind && !(IsBoolean(old) && IsBoolean(sent)))
        {
            problems.Add($"{path}: {old.ValueKind} before, {sent.ValueKind} now");
            return;
        }

        if (old.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in old.EnumerateObject())
            {
                if (!sent.TryGetProperty(property.Name, out var value))
                {
                    problems.Add($"{path}.{property.Name}: missing");
                    continue;
                }

                Compare(property.Value, value, $"{path}.{property.Name}", problems);
            }
        }
        else if (old.ValueKind == JsonValueKind.Array && old.GetArrayLength() > 0 && sent.GetArrayLength() > 0)
        {
            Compare(old[0], sent[0], path + "[0]", problems);
        }
    }

    private static bool IsBoolean(JsonElement element) => element.ValueKind is JsonValueKind.True or JsonValueKind.False;
}
