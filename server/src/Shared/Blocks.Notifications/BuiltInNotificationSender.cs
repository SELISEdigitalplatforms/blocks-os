using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Blocks.Notifications;

/// <summary>Names of the built-in notification configurations (seeded in every tenant). Union of os's and logic's; data sends literal names.</summary>
public static class BuiltInNotificationNames
{
    public const string DataMigrationFailed = "os-data-migration-failed";
    public const string ProjectSetupFailed = "os-project-setup-failed";
    public const string ProjectMemberRemoved = "os-project-member-removed";
    public const string ProjectOwnershipTransferred = "os-project-ownership-transferred";
    public const string ProjectAccessChanged = "os-project-access-changed";
    public const string CustomDomainStatus = "os-custom-domain-status";
    public const string EmailTemplateCopyFinished = "os-email-template-copy-finished";
    public const string EmailTemplateDeleteFinished = "os-email-template-delete-finished";

    public const string WorkflowRunFailed = "logic-workflow-run-failed";
    public const string ScheduledTriggerDropped = "logic-scheduled-trigger-dropped";
    public const string FunctionBuildFinished = "logic-function-build-finished";
    public const string FunctionRunFailed = "logic-function-run-failed";
    public const string MailSendFailed = "logic-mail-send-failed";
    public const string ScheduleRegistrationFailed = "logic-schedule-registration-failed";
    public const string FunctionChangedByOther = "logic-function-changed-by-other";

    /// <summary>An export file is ready, or the export failed (Console built-in shared by every area, #283).</summary>
    public const string ExportFinished = "export-finished";
    /// <summary>An import finished, or failed (Console built-in shared by every area, #283).</summary>
    public const string ImportFinished = "import-finished";
}

/// <summary>
/// One built-in notification (os form). The payload carries ids and short text only, never values, passwords,
/// tokens, certificate content, error messages or other people's emails. One exception: a refused invitation names the
/// invited address to the person who typed it, or to the project's owners.
/// </summary>
public sealed class BuiltInNotification
{
    public required string ConfigurationName { get; init; }
    public required string Event { get; init; }
    public required string Title { get; init; }
    public string Description { get; init; } = string.Empty;
    public bool? IsSuccess { get; init; }

    /// <summary>Entity ids added to the payload under their own key. Null values are left out.</summary>
    public IReadOnlyDictionary<string, string?> Ids { get; init; } = new Dictionary<string, string?>();

    /// <summary>Recipients. Blank ids and duplicates are dropped.</summary>
    public IEnumerable<string?> UserIds { get; init; } = [];

    /// <summary>Tenant to send in. Null: the caller's tenant (<c>OriginalTenantId</c>, else <c>TenantId</c>).</summary>
    public string? TenantId { get; init; }

    /// <summary>Organization of the send. Null: the token's organization when the send is in the token's tenant.</summary>
    public string? OrganizationId { get; init; }
}

/// <summary>One notification for the Genesis publisher with a free-form payload (data form).</summary>
public sealed record BuiltInPayloadNotification(
    string TenantId,
    string ConfigurationName,
    IReadOnlyList<string> UserIds,
    object Payload,
    string? ResponseKey = null,
    string? ResponseValue = null,
    string? OrganizationId = null,
    bool IncludeImpersonatedActor = true);

/// <summary>What a built-in notification says (logic form). Ids and short fixed text only.</summary>
public sealed record BuiltInNotificationPayload(
    string Event,
    string Title,
    string Description,
    bool? IsSuccess = null,
    IReadOnlyDictionary<string, string?>? Ids = null);

/// <summary>Queues a built-in notification on the Genesis publisher. Best effort: never throws.</summary>
public interface IBuiltInNotificationSender
{
    /// <summary>os form.</summary>
    Task<bool> SendAsync(BuiltInNotification notification, CancellationToken cancellationToken = default);

    /// <summary>data form.</summary>
    Task<bool> SendAsync(BuiltInPayloadNotification notification);

    /// <summary>logic form: named users. <paramref name="throttleKey"/> limits repeats of the same alert (across processes when Redis is there).</summary>
    Task<bool> SendAsync(
        string tenantId,
        string configurationName,
        IReadOnlyCollection<string>? userIds,
        BuiltInNotificationPayload payload,
        string? throttleKey = null,
        CancellationToken cancellationToken = default);

    /// <summary>logic form: no named user; the configuration's audience decides who receives it.</summary>
    Task<bool> SendToTenantAdminsAsync(
        string tenantId,
        string configurationName,
        BuiltInNotificationPayload payload,
        string? throttleKey = null,
        CancellationToken cancellationToken = default);
}

public static class BuiltInNotificationServiceCollectionExtensions
{
    /// <summary>Registers the one sender. Safe to call from every module and host. The host also needs the Genesis publisher.</summary>
    public static IServiceCollection AddBuiltInNotificationSender(this IServiceCollection services)
    {
        services.TryAddSingleton<IBuiltInNotificationSender, BuiltInNotificationSender>();
        return services;
    }
}

/// <inheritdoc />
public sealed class BuiltInNotificationSender : IBuiltInNotificationSender
{
    public const string ThrottleSecondsSetting = "BuiltInNotification:ThrottleSeconds";
    public const int DefaultThrottleSeconds = 300;
    public const int MaxThrottleKeys = 1000;
    public const int MaxDescriptionLength = 200;
    internal const string ThrottleKeyPrefix = "blocks:notification-throttle:";
    private static readonly TimeSpan RedisBound = TimeSpan.FromSeconds(1);

    private static readonly JsonSerializerOptions PayloadJson = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastSent = new();
    private readonly INotificationPublisher _publisher;
    private readonly ILogger<BuiltInNotificationSender>? _logger;
    private readonly IConfiguration? _configuration;
    private readonly ICacheClient? _cache;
    private readonly TimeProvider _time;

    public BuiltInNotificationSender(
        INotificationPublisher publisher,
        ILogger<BuiltInNotificationSender>? logger = null,
        IConfiguration? configuration = null,
        ICacheClient? cache = null,
        TimeProvider? time = null)
    {
        _publisher = publisher;
        _logger = logger;
        _configuration = configuration;
        _cache = cache;
        _time = time ?? TimeProvider.System;
    }

    // ---- shared helpers (data form) ----

    /// <summary>The non-empty user ids, without duplicates.</summary>
    public static List<string> Recipients(params string?[] userIds) =>
        userIds.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u!).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The given users plus, when a root user acts inside a project (impersonated), the acting user.</summary>
    public static List<string> NamedUsers(IEnumerable<string?>? userIds, BlocksContext? context)
    {
        var named = Recipients((userIds ?? []).ToArray());
        if (context is { Impersonated: true } && !string.IsNullOrWhiteSpace(context.UserId)
            && !named.Contains(context.UserId, StringComparer.Ordinal))
        {
            named.Add(context.UserId);
        }

        return named;
    }

    // ---- data form ----

    public Task<bool> SendAsync(BuiltInPayloadNotification notification)
    {
        if (notification is null || string.IsNullOrWhiteSpace(notification.ConfigurationName))
            return Task.FromResult(false);

        var context = BlocksContext.GetContext();
        var organizationId = string.IsNullOrWhiteSpace(notification.OrganizationId)
            ? context?.OrganizationId
            : notification.OrganizationId;

        return Task.FromResult(TryPublish(notification.ConfigurationName, new NotificationRequest
        {
            Name = notification.ConfigurationName,
            TenantId = string.IsNullOrWhiteSpace(notification.TenantId) ? null : notification.TenantId,
            NamedUserIds = NamedUsers(notification.UserIds, notification.IncludeImpersonatedActor ? context : null),
            OrganizationId = organizationId,
            Payload = notification.Payload,
            ResponseKey = notification.ResponseKey,
            ResponseValue = notification.ResponseValue
        }));
    }

    /// <summary>
    /// Hands the request to the Genesis publisher. A built-in notification is best effort: a publisher that throws is
    /// logged as a Warning and the caller gets <c>false</c>, never the exception (as os's sender always did).
    /// </summary>
    private bool TryPublish(string configurationName, NotificationRequest request)
    {
        try
        {
            _publisher.Publish(request);
            return true;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Built-in notification {ConfigurationName} not sent: {Status}", configurationName, ex.GetType().Name);
            return false;
        }
    }

    // ---- os form ----

    public Task<bool> SendAsync(BuiltInNotification notification, CancellationToken cancellationToken = default)
    {
        var name = notification?.ConfigurationName ?? string.Empty;

        try
        {
            ArgumentNullException.ThrowIfNull(notification);
            var context = BlocksContext.GetContext();

            var tenantId = ResolveTenantId(notification.TenantId, context);
            if (string.IsNullOrWhiteSpace(tenantId))
            {
                _logger?.LogDebug("Built-in notification {ConfigurationName} skipped: no tenant", name);
                return Task.FromResult(false);
            }

            _publisher.Publish(new NotificationRequest
            {
                Name = name,
                TenantId = tenantId,
                OrganizationId = notification.OrganizationId ?? OsContextOrganization(context, tenantId),
                NamedUserIds = OsNamedUsers(notification, context),
                Payload = BuildPayload(notification),
                ResponseKey = name,
                ResponseValue = notification.Event
            });

            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Built-in notification {ConfigurationName} not sent: {Status}", name, ex.GetType().Name);
            return Task.FromResult(false);
        }
    }

    private static List<string> OsNamedUsers(BuiltInNotification notification, BlocksContext? context)
    {
        IEnumerable<string?> ids = notification.UserIds;
        if (context is { Impersonated: true })
        {
            ids = ids.Append(context.UserId);
        }

        return ids
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The JSON string the Notifier stores and pushes: <c>{event, title, description, isSuccess?, ids…, occurredAt}</c>.</summary>
    public static string BuildPayload(BuiltInNotification notification)
    {
        var payload = new Dictionary<string, object?>
        {
            ["event"] = notification.Event,
            ["title"] = notification.Title,
            ["description"] = notification.Description
        };

        if (notification.IsSuccess.HasValue)
        {
            payload["isSuccess"] = notification.IsSuccess.Value;
        }

        foreach (var (key, value) in notification.Ids)
        {
            if (value is not null && !payload.ContainsKey(key))
            {
                payload[key] = value;
            }
        }

        payload["occurredAt"] = DateTime.UtcNow;
        return JsonSerializer.Serialize(payload, PayloadJson);
    }

    private static string? OsContextOrganization(BlocksContext? context, string tenantId) =>
        context is not null && string.Equals(context.TenantId, tenantId, StringComparison.Ordinal) ? context.OrganizationId : null;

    private static string ResolveTenantId(string? explicitTenantId, BlocksContext? context)
    {
        if (!string.IsNullOrWhiteSpace(explicitTenantId))
        {
            return explicitTenantId;
        }

        if (!string.IsNullOrWhiteSpace(context?.OriginalTenantId))
        {
            return context.OriginalTenantId;
        }

        return context?.TenantId ?? string.Empty;
    }

    // ---- logic form ----

    public Task<bool> SendAsync(
        string tenantId,
        string configurationName,
        IReadOnlyCollection<string>? userIds,
        BuiltInNotificationPayload payload,
        string? throttleKey = null,
        CancellationToken cancellationToken = default)
    {
        var users = userIds?.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.Ordinal).ToList() ?? [];
        if (users.Count == 0)
        {
            _logger?.LogDebug("Built-in notification {ConfigurationName} skipped (tenant {TenantId}): no recipient", configurationName, tenantId);
            return Task.FromResult(false);
        }

        return PublishAsync(tenantId, configurationName, users, payload, throttleKey, cancellationToken);
    }

    public Task<bool> SendToTenantAdminsAsync(
        string tenantId,
        string configurationName,
        BuiltInNotificationPayload payload,
        string? throttleKey = null,
        CancellationToken cancellationToken = default) =>
        PublishAsync(tenantId, configurationName, [], payload, throttleKey, cancellationToken);

    private async Task<bool> PublishAsync(
        string tenantId, string configurationName, List<string> userIds, BuiltInNotificationPayload payload,
        string? throttleKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            _logger?.LogDebug("Built-in notification {ConfigurationName} skipped: no tenant", configurationName);
            return false;
        }

        // The throttle window (local and Redis SET NX) is claimed here, before Publish. A publish that then fails (TryPublish
        // logs and swallows it) still holds the window, so the same alert is suppressed for the rest of it (5 minutes).
        // Old logic's sender had the same order; it is kept on purpose.
        bool throttled;
        try
        {
            throttled = await IsThrottledAsync(tenantId, configurationName, throttleKey, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled: nothing is sent, and the sender never throws.
            _logger?.LogDebug("Built-in notification {ConfigurationName} not sent: cancelled", configurationName);
            return false;
        }

        if (throttled)
        {
            _logger?.LogDebug("Built-in notification {ConfigurationName} skipped (tenant {TenantId}): repeated within the throttle window", configurationName, tenantId);
            return false;
        }

        return TryPublish(configurationName, new NotificationRequest
        {
            Name = configurationName,
            TenantId = tenantId,
            NamedUserIds = userIds,
            OrganizationId = LogicContextOrganization(tenantId),
            Payload = BuildLogicPayload(payload),
            ResponseKey = configurationName,
            ResponseValue = payload.IsSuccess?.ToString() ?? "Sent",
        });
    }

    private static string? LogicContextOrganization(string tenantId)
    {
        var context = BlocksContext.GetContext();
        return context is not null && string.Equals(context.TenantId, tenantId, StringComparison.Ordinal)
               && !string.IsNullOrWhiteSpace(context.OrganizationId)
            ? context.OrganizationId
            : null;
    }

    private static string BuildLogicPayload(BuiltInNotificationPayload payload)
    {
        var fields = new Dictionary<string, object?>
        {
            ["event"] = payload.Event,
            ["title"] = payload.Title,
            ["description"] = Truncate(payload.Description),
        };
        if (payload.IsSuccess is { } ok)
        {
            fields["isSuccess"] = ok;
        }

        foreach (var (key, value) in payload.Ids ?? new Dictionary<string, string?>())
        {
            if (!string.IsNullOrWhiteSpace(key) && !fields.ContainsKey(key))
            {
                fields[key] = value;
            }
        }

        fields["occurredAt"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        return JsonSerializer.Serialize(fields, CamelJson);
    }

    private static string Truncate(string text) =>
        text.Length <= MaxDescriptionLength ? text : text[..MaxDescriptionLength];

    /// <summary>
    /// True when the same alert was sent inside the window, by this process or (with Redis) by any other.
    /// Records the send otherwise. A Redis failure never blocks a notification: the in-process check alone decides.
    /// </summary>
    private async Task<bool> IsThrottledAsync(string tenantId, string configurationName, string? throttleKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(throttleKey))
        {
            return false;
        }

        var seconds = int.TryParse(_configuration?[ThrottleSecondsSetting], NumberStyles.None, CultureInfo.InvariantCulture, out var s) && s >= 0
            ? s
            : DefaultThrottleSeconds;
        var window = TimeSpan.FromSeconds(seconds);
        var now = _time.GetUtcNow();
        var key = $"{tenantId}|{configurationName}|{throttleKey}";

        if (LocalThrottled(key, now, window))
        {
            return true;
        }

        if (_cache is null || window <= TimeSpan.Zero)
        {
            return false;
        }

        try
        {
            // SET NX with the window as expiry: exactly one process wins the window.
            var claimed = await Task.Run(() => _cache.CacheDatabase().StringSetAsync(ThrottleKeyPrefix + key, "1", window, When.NotExists), CancellationToken.None)
                .WaitAsync(RedisBound, ct).ConfigureAwait(false);
            return !claimed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Notification throttle: Redis unavailable, using the in-process window only");
            return false;
        }
    }

    private bool LocalThrottled(string key, DateTimeOffset now, TimeSpan window)
    {
        if (_lastSent.Count >= MaxThrottleKeys)
        {
            foreach (var old in _lastSent.Where(p => now - p.Value >= window).Select(p => p.Key).ToList())
            {
                _lastSent.TryRemove(old, out _);
            }

            if (_lastSent.Count >= MaxThrottleKeys)
            {
                foreach (var oldest in _lastSent.OrderBy(p => p.Value).Take(MaxThrottleKeys / 2).Select(p => p.Key).ToList())
                {
                    _lastSent.TryRemove(oldest, out _);
                }
            }
        }

        var throttled = false;
        _lastSent.AddOrUpdate(
            key,
            now,
            (_, last) =>
            {
                if (now - last < window)
                {
                    throttled = true;
                    return last;
                }

                return now;
            });
        return throttled;
    }
}
