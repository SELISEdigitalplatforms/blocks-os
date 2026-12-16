using System.Text.Json.Nodes;
using Blocks.DataAccess;
using Blocks.DataTransfer.Areas;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Integration.Services;
using Configuration.DomainService.Notification.Push;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.Services;
using Configuration.DomainService.Notification.Validators;
using Configuration.DomainService.Shared.Services;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.Notification.Transfer;

/// <summary>
/// The notification configurations of a project (story #258, build order 4). Found by name (exact, as the service saves
/// by name), in any project; ticked rows are created or updated. Built-in configurations are neither exported nor
/// changed. Receivers travel by role and permission; user ids belong to one project and stay as they are here.
/// </summary>
public sealed class NotificationConfigTransferArea : TransferArea
{
    public const string Name = "notification-config";

    public override string Area => Name;

    public override string Format => "blocks.os.notification-config";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Notification";

    public override string JobQueue => Shared.Utilities.Constants.DataTransferQueue;
}

/// <summary>The item logic of <see cref="NotificationConfigTransferArea"/>: one configuration with its receivers, channels and push options.</summary>
public sealed class NotificationConfigTransferItems(IConfigurationService configurations, INotificationPushOptionsService pushOptions) : TransferItems
{
    public override string Area => NotificationConfigTransferArea.Name;

    /// <summary>The service finds a configuration by its exact name.</summary>
    public override StringComparer KeyComparer => StringComparer.Ordinal;

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var all = (await HereAsync(withPushOptions: true).ConfigureAwait(false)).Where(e => !e.BuiltIn).ToList();
        if (ids is null) return [.. all.Select(e => e.Item)];

        var byId = all.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var missing = ids.Where(id => !byId.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return [.. ids.Select(id => byId[id].Item)];
    }

    public override string? KeyOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Text(item, "name");
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync(withPushOptions: true).ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        await SaveAsync(item, null, null).ConfigureAwait(false);
        var name = KeyOf(item);
        return (await HereAsync(withPushOptions: false).ConfigureAwait(false)).FirstOrDefault(e => KeyComparer.Equals(e.Key, name))?.Id ?? string.Empty;
    }

    public override async Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(item);
        var stored = await configurations.GetNotificationConfigurationAsync(new GetNotificationConfigurationRequest { ItemId = existing.Id }).ConfigureAwait(false);
        await SaveAsync(item, existing, stored).ConfigureAwait(false);
    }

    private async Task SaveAsync(JsonObject item, TransferExisting? existing, NotificationConfiguration? stored)
    {
        var update = existing is not null;
        // A personal (audience-locked) notice keeps its receivers, push message and push options as they are here.
        var locked = stored?.AudienceLocked == true;
        var request = new SaveNotificationConfigurationRequest
        {
            Name = Text(item, "name")!,
            ChannelToNotify = EnumOf<NotifierTypes>(item, "channelToNotify"),
            NotificationType = EnumOf<NotificationReceiverTypes>(item, "notificationType"),
            EnablePersistence = Flag(item, "enablePersistence") ?? false,
            NotifyMethod = Text(item, "notifyMethod") ?? string.Empty,
            IsUpdateRequest = update,
            // Every field is sent: an empty value clears what the file does not have, so the configuration matches the file.
            IsDisabled = Flag(item, "isDisabled") ?? false,
            Description = Text(item, "description") ?? string.Empty,
            Importance = EnumOf<NotificationImportance>(item, "importance"),
            Kind = EnumOf<NotificationKind>(item, "kind"),
            SourceService = Text(item, "sourceService") ?? string.Empty,
            ConsumerAppRecommendation = Text(item, "consumerAppRecommendation") ?? string.Empty,
            ConsumerAppNote = Text(item, "consumerAppNote") ?? string.Empty,
            Scope = EnumOf<NotificationScope>(item, "scope"),
            RateLimitPerMinute = item["rateLimitPerMinute"] is JsonValue rate && rate.TryGetValue<int>(out var perMinute) ? perMinute : 0,
            LiveEnabled = Flag(item, "liveEnabled") ?? true,
            PushEnabled = Flag(item, "pushEnabled") ?? false,
        };

        if (!locked)
        {
            request.Audience = AudienceOf(item["audience"] as JsonObject, stored?.Audience?.UserIds, update);
            request.PushTemplate = PushTemplateOf(item["pushTemplate"] as JsonObject, update);
            request.PushPlatforms = Texts(item["pushPlatforms"]) is { Count: > 0 } platforms ? platforms
                : existing?.Item.ContainsKey("pushPlatforms") == true ? [] : null;
            request.PushOptions = item["pushOptions"] is JsonObject options ? Read<NotificationPushOptions>(options, "pushOptions")
                : existing?.Item.ContainsKey("pushOptions") == true ? new NotificationPushOptions() : null;
        }

        var answer = await configurations.SaveNotificationConfigurationAsync(request).ConfigureAwait(false);
        if (!answer.IsSuccess) throw Invalid(answer.Errors?.Keys.FirstOrDefault(k => !string.IsNullOrWhiteSpace(k)) is { } field ? Camel(field) : "name");
    }

    /// <summary>
    /// The file's receivers with the user ids kept here (they name users of one project). On a create without receivers
    /// none are sent; on an update without them they are cleared to the user ids here.
    /// </summary>
    private static NotificationAudience? AudienceOf(JsonObject? audience, List<string>? userIdsHere, bool update)
    {
        if (audience is null && !update) return null;
        var read = audience is null ? new NotificationAudience() : Read<NotificationAudience>(audience, "audience");
        read.UserIds = [.. userIdsHere ?? []];
        read.Roles ??= [];
        read.Permissions ??= [];
        read.Filters ??= [];
        return read;
    }

    private static NotificationPushTemplate? PushTemplateOf(JsonObject? template, bool update) =>
        template is not null ? Read<NotificationPushTemplate>(template, "pushTemplate")
        : update ? new NotificationPushTemplate() : null;

    /// <summary>Every configuration here, as the file carries it; built-in ones marked.</summary>
    private async Task<List<TransferExisting>> HereAsync(bool withPushOptions)
    {
        // A page size of 0 lists every configuration (KV and the legacy collection alike).
        var answer = await configurations.GetNotificationConfigurationsAsync(new GetNotificationConfigurationsRequest { Page = 0, PageSize = 0 }).ConfigureAwait(false);
        var here = new List<TransferExisting>();
        foreach (var configuration in answer?.Configurations ?? [])
        {
            if (string.IsNullOrWhiteSpace(configuration.ItemId) || string.IsNullOrWhiteSpace(configuration.Name)) continue;
            var options = withPushOptions && !configuration.IsBuiltIn ? await pushOptions.GetAsync(configuration.Name).ConfigureAwait(false) : null;
            here.Add(new TransferExisting(configuration.ItemId, configuration.Name, ItemOf(configuration, options), configuration.IsBuiltIn));
        }

        return here;
    }

    internal static JsonObject ItemOf(NotificationConfiguration configuration, NotificationPushOptionsRecord? options)
    {
        var item = new JsonObject
        {
            ["name"] = configuration.Name,
            ["notifyMethod"] = configuration.NotifyMethod,
            ["channelToNotify"] = configuration.ChannelToNotify.ToString(),
            ["notificationType"] = configuration.NotificationType.ToString(),
            ["enablePersistence"] = configuration.EnablePersistence,
        };
        if (configuration.IsDisabled) item["isDisabled"] = true;
        Put(item, "description", configuration.Description);
        if (configuration.Importance != default) item["importance"] = configuration.Importance.ToString();
        if (configuration.Kind != default) item["kind"] = configuration.Kind.ToString();
        Put(item, "sourceService", configuration.SourceService);
        Put(item, "consumerAppRecommendation", configuration.ConsumerAppRecommendation);
        Put(item, "consumerAppNote", configuration.ConsumerAppNote);
        if (configuration.Scope != default) item["scope"] = configuration.Scope.ToString();
        if (AudienceItem(configuration.Audience) is { } audience) item["audience"] = audience;
        if (configuration.RateLimitPerMinute != 0) item["rateLimitPerMinute"] = configuration.RateLimitPerMinute;

        var channels = configuration.EffectiveChannels();
        item["liveEnabled"] = channels.Live;
        item["pushEnabled"] = channels.Push;
        if (configuration.PushTemplate is { } template
            && (!string.IsNullOrWhiteSpace(template.TitleKey) || !string.IsNullOrWhiteSpace(template.BodyKey) || !string.IsNullOrWhiteSpace(template.Link)))
        {
            var push = new JsonObject { ["titleKey"] = template.TitleKey ?? string.Empty, ["bodyKey"] = template.BodyKey ?? string.Empty };
            Put(push, "link", template.Link);
            item["pushTemplate"] = push;
        }

        if (options?.Platforms is { Count: > 0 } platforms) item["pushPlatforms"] = new JsonArray([.. platforms.Select(p => (JsonNode)p)]);
        if (PushOptionsItem(options) is { } pushOptionsItem) item["pushOptions"] = pushOptionsItem;
        return item;
    }

    /// <summary>The receivers without user ids; null when nothing is left.</summary>
    private static JsonObject? AudienceItem(NotificationAudience? audience)
    {
        if (audience is null) return null;
        var item = new JsonObject();
        if (audience.Level != default) item["level"] = audience.Level.ToString();
        if (audience.Match != default) item["match"] = audience.Match.ToString();
        if (audience.Roles is { Count: > 0 } roles) item["roles"] = new JsonArray([.. roles.Select(r => (JsonNode)r)]);
        if (audience.Permissions is { Count: > 0 } permissions) item["permissions"] = new JsonArray([.. permissions.Select(p => (JsonNode)p)]);
        if (audience.Filters is { Count: > 0 } filters)
        {
            item["filters"] = new JsonArray([.. filters.Where(f => f is not null).Select(f =>
            {
                var filter = new JsonObject { ["context"] = f.Context };
                Put(filter, "actionName", f.ActionName);
                Put(filter, "value", f.Value);
                return (JsonNode)filter;
            })]);
        }

        if (audience.AlsoNamedUsers) item["alsoNamedUsers"] = true;
        if (audience.AlsoDoneBy) item["alsoDoneBy"] = true;
        return item.Count == 0 ? null : item;
    }

    private static JsonObject? PushOptionsItem(NotificationPushOptionsRecord? options)
    {
        if (options is null) return null;
        var node = System.Text.Json.JsonSerializer.SerializeToNode(
            new NotificationPushOptions { WebLink = options.WebLink, Android = options.Android, Ios = options.Ios, Web = options.Web },
            _jsonOptions) as JsonObject;
        return node is { Count: > 0 } ? node : null;
    }

    private static readonly System.Text.Json.JsonSerializerOptions _jsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static T Read<T>(JsonObject node, string field)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<T>(node, _jsonOptions) ?? throw Invalid(field);
        }
        catch (System.Text.Json.JsonException)
        {
            throw Invalid(field);
        }
    }

    private static TEnum EnumOf<TEnum>(JsonObject item, string field)
        where TEnum : struct, System.Enum
    {
        if (Text(item, field) is not { } text) return default;
        return System.Enum.TryParse<TEnum>(text, ignoreCase: true, out var value) && System.Enum.IsDefined(value) ? value : throw Invalid(field);
    }

    private static bool? Flag(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    private static void Put(JsonObject item, string field, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) item[field] = value;
    }

    private static List<string> Texts(JsonNode? node) =>
        [.. (node as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var text) ? text.Trim() : null).OfType<string>().Where(t => t.Length > 0)];

    /// <summary>Text as the file has it (a name is matched exactly); null when blank.</summary>
    private static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}

public static class NotificationConfigTransferServiceCollectionExtensions
{
    /// <summary>
    /// The notification configuration transfer area (Api and the os worker part). The configuration service and what it
    /// needs are added only when not there yet: the Api has them from <c>AddConfigurationServices</c>, the worker gets
    /// them here.
    /// </summary>
    public static IServiceCollection AddNotificationConfigTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddBlocksDataAccessOnce();
        services.AddHttpContextAccessor();
        services.TryAddSingleton<IConfigurationRepository, ConfigurationRepository>();
        services.TryAddSingleton<IValidator<SaveNotificationConfigurationRequest>, NotificationConfigurationValidator>();
        services.TryAddSingleton<IIamClient, IamClient>();
        services.TryAddSingleton<INotificationAudienceGrantGuard, NotificationAudienceGrantGuard>();
        services.TryAddSingleton<INotificationPushOptionsRepository, NotificationPushOptionsRepository>();
        services.TryAddSingleton<INotificationPushOptionsService, NotificationPushOptionsService>();
        services.TryAddSingleton<IConsoleNotificationConfigReader, ConsoleNotificationConfigReader>();
        services.TryAddSingleton<IConfigurationService, ConfigurationService>();
        return services.AddNameKeyTransfer<NotificationConfigTransferArea, NotificationConfigTransferItems>();
    }
}
