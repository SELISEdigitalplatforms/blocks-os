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
using Localization.DomainService.Services;
using Localization.DomainService.Services.UilmStorage;
using LocalizationEvents = Localization.DomainService.Shared.Events;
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
        // Story #258: the os part's transfer jobs (the Api sends the job id only).
        typeof(Blocks.DataTransfer.Jobs.DataTransferJobMessage),
    }.ToDictionary(t => t.Name);

    private static readonly Dictionary<string, Type> LocalizationMessages = new[]
    {
        typeof(LocalizationEvents.GenerateUilmFilesEvent), typeof(LocalizationEvents.TranslateAllEvent), typeof(LocalizationEvents.TranslateBlocksLanguageKeyEvent),
        typeof(LocalizationEvents.TranslateBlocksLanguageKeysEvent), typeof(LocalizationEvents.UilmImportEvent), typeof(LocalizationEvents.UilmExportEvent),
        typeof(LocalizationEvents.EnvironmentDataMigrationEvent), typeof(LocalizationEvents.RecheckGlossaryViolationsEvent), typeof(PublishScheduleCommand),
        typeof(LocalizationEvents.UilmImportAnalysisEvent),
        // Story #258: the localization part's transfer jobs (the Api sends the job id only).
        typeof(Blocks.DataTransfer.Jobs.DataTransferJobMessage),
    }.ToDictionary(t => t.Name);

    private static Type MessageType(string name) =>
        OsMessages.TryGetValue(name, out var os) ? os : LocalizationMessages[name];

    /// <summary>Fixture keys: the type name, or <c>Type.variant</c> for a legacy or richer body of the same type.</summary>
    public static TheoryData<string> Os => new([.. OsMessages.Keys,
        "CreateUserByEmailPostEvent.legacy", "EmailTemplateCopyCommand.legacy", "BuiltInNotificationConfigurationChangedEvent.withsnapshot"]);

    /// <summary>
    /// Localization.Worker's 10 messages (JSON written by the cut-off types; the review analysis event as the Api sends it, #305), the body from before ForceUpload existed, the export
    /// body from before FileName and RequestedAt existed (SPEC23), the import body from before ReviewId and ContentHash existed (SPEC20)
    /// and the review analysis body from before the XLF settings existed (#416).
    /// </summary>
    public static TheoryData<string> Localization => new([.. LocalizationMessages.Keys, "GenerateUilmFilesEvent.legacy", "UilmExportEvent.legacy", "UilmImportEvent.legacy",
        "UilmImportAnalysisEvent.legacy"]);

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
        var type = MessageType(name);
        var recording = typeof(RecordingConsumer<>).MakeGenericType(type);
        var services = new ServiceCollection();
        services.AddSingleton(typeof(IConsumer<>).MakeGenericType(type), recording);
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
    public void Every_os_consumer_message_has_a_fixture()
    {
        var fixtures = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "messages"), "*.json")
            .Select(Path.GetFileNameWithoutExtension);

        fixtures.Should().Contain(OsHost.ConsumerTableTests.ConsumedMessages);
        OsMessages.Keys.Should().BeEquivalentTo(OsHost.ConsumerTableTests.ConsumedMessages);
        fixtures.Should().Contain(["CreateUserByEmailPostEvent.legacy", "EmailTemplateCopyCommand.legacy",
            "BuiltInNotificationConfigurationChangedEvent.withsnapshot"]);
    }

    [Fact]
    public void Every_localization_consumer_message_has_a_fixture()
    {
        var fixtures = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "messages"), "*.json")
            .Select(Path.GetFileNameWithoutExtension);

        fixtures.Should().Contain(LocalizationHost.ConsumerTableTests.ConsumedMessages);
        LocalizationMessages.Keys.Should().BeEquivalentTo(LocalizationHost.ConsumerTableTests.ConsumedMessages);
        fixtures.Should().Contain("GenerateUilmFilesEvent.legacy");
        fixtures.Should().Contain("UilmExportEvent.legacy");
        fixtures.Should().Contain("UilmImportEvent.legacy");
        fixtures.Should().Contain("UilmImportAnalysisEvent.legacy");
    }

    [Fact]
    public async Task Spec23_C19_an_export_event_queued_before_file_names_were_sent_has_none()
    {
        var legacy = (LocalizationEvents.UilmExportEvent)await DeliverAsync("UilmExportEvent.legacy");
        legacy.FileName.Should().BeNull();
        legacy.RequestedAt.Should().BeNull();
        legacy.FileId.Should().Be("value-FileId");

        var current = (LocalizationEvents.UilmExportEvent)await DeliverAsync("UilmExportEvent");
        current.FileName.Should().Be("value-FileName");
        current.RequestedAt.Should().Be(new DateTime(2026, 12, 2, 9, 30, 15, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Localization_legacy_body_gets_the_default_of_the_missing_property()
    {
        var legacy = (LocalizationEvents.GenerateUilmFilesEvent)await DeliverAsync("GenerateUilmFilesEvent.legacy");
        legacy.ForceUpload.Should().BeFalse();
        legacy.Guid.Should().Be("value-Guid");

        var current = (LocalizationEvents.GenerateUilmFilesEvent)await DeliverAsync("GenerateUilmFilesEvent");
        current.ForceUpload.Should().BeTrue();
    }

    [Fact]
    public async Task Spec20_C19_an_import_body_from_before_the_review_imports_on_the_direct_path()
    {
        var legacy = (LocalizationEvents.UilmImportEvent)await DeliverAsync("UilmImportEvent.legacy");
        legacy.FileId.Should().Be("value-FileId");
        legacy.MessageCoRelationId.Should().Be("value-MessageCoRelationId");
        legacy.ReviewId.Should().BeNull();
        legacy.ContentHash.Should().BeNull();

        var current = (LocalizationEvents.UilmImportEvent)await DeliverAsync("UilmImportEvent");
        current.ReviewId.Should().Be("value-ReviewId");
        current.ContentHash.Should().Be("value-ContentHash");
    }

    [Fact]
    public async Task Issue305_the_review_analysis_event_reaches_its_consumer_with_every_field()
    {
        var analysis = (LocalizationEvents.UilmImportAnalysisEvent)await DeliverAsync("UilmImportAnalysisEvent");

        analysis.Should().BeEquivalentTo(new LocalizationEvents.UilmImportAnalysisEvent
        {
            ReviewId = "value-ReviewId", FileId = "value-FileId", ProjectKey = "value-ProjectKey",
            CreatedBy = "value-CreatedBy", MessageCoRelationId = "value-MessageCoRelationId",
            XlfLanguage = "value-XlfLanguage", XlfModuleId = "value-XlfModuleId", XlfNewModuleName = "value-XlfNewModuleName",
        });
    }

    [Fact]
    public async Task Issue416_an_analysis_event_queued_before_the_xlf_settings_has_none()
    {
        var legacy = (LocalizationEvents.UilmImportAnalysisEvent)await DeliverAsync("UilmImportAnalysisEvent.legacy");

        legacy.ReviewId.Should().Be("value-ReviewId");
        (legacy.XlfLanguage, legacy.XlfModuleId, legacy.XlfNewModuleName).Should().Be((null, null, null));
    }

    [Fact]
    public async Task Issue555_a_refused_invitation_names_the_address_and_the_inviter()
    {
        var refused = (CreateUserByEmailPostEvent)await DeliverAsync("CreateUserByEmailPostEvent.refused");

        refused.Should().BeEquivalentTo(new CreateUserByEmailPostEvent
        {
            Key = "", UserId = "", EventType = "ProjectInvitation", TenantId = "tenant-1;tenant-2",
            Success = false, FailureReason = "email_not_allowed", Email = "invitee@example.test", RequestedByUserId = "user-1",
        });
    }

    [Fact]
    public async Task Legacy_bodies_get_the_defaults_of_the_missing_properties()
    {
        var user = (CreateUserByEmailPostEvent)await DeliverAsync("CreateUserByEmailPostEvent.legacy");
        user.Success.Should().BeNull();
        user.FailureReason.Should().BeNull();
        user.KeyExpiresAtUtc.Should().BeNull();
        (user.Email, user.RequestedByUserId).Should().Be((null, null));

        var copy = (EmailTemplateCopyCommand)await DeliverAsync("EmailTemplateCopyCommand.legacy");
        copy.Existing.Should().Be(EmailTemplateCopyExisting.Keep);

        var changed = (BuiltInNotificationConfigurationChangedEvent)await DeliverAsync("BuiltInNotificationConfigurationChangedEvent.withsnapshot");
        changed.Snapshot.Should().NotBeNull();
        changed.Snapshot!.Name.Should().Be("os-project-created");
    }

    [Theory]
    [MemberData(nameof(Os))]
    [MemberData(nameof(Localization))]
    public async Task Old_json_reaches_the_consumer_as_the_new_type(string key)
    {
        var payload = await DeliverAsync(key);

        payload.Should().BeOfType(MessageType(TypeName(key)));
    }

    [Theory]
    [MemberData(nameof(Os))]
    [MemberData(nameof(Localization))]
    public async Task Old_json_keeps_every_value(string key)
    {
        var name = TypeName(key);
        var payload = await DeliverAsync(key);

        using var original = JsonDocument.Parse(Fixture(key));
        using var roundTripped = JsonDocument.Parse(JsonSerializer.Serialize(payload, MessageType(name)));

        // The new type has neither dropped nor gained a property.
        var typeProperties = MessageType(name).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name);
        var fixtureProperties = original.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        typeProperties.Should().Contain(fixtureProperties);
        if (key == name && !MessageType(name).Namespace!.StartsWith("Blocks.Genesis", StringComparison.Ordinal))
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
