using System.Text.Json;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Notification.ResponseModel;

namespace Api.Composition.Logic;

/// <summary>
/// Adapters that give logic's endpoints the response shapes they had before Phase 5, now that logic uses os's
/// <c>Configuration.DomainService</c> and <c>Identifier.DomainService</c>. The logic area itself comes in stage B2.
/// </summary>
public static class LogicNotificationConfigurationMapper
{
    /// <summary>
    /// os's <c>Notification/Get</c> answers a <see cref="NotificationConfigurationDetail"/> (the stored fields plus the
    /// push platforms and options). Logic's answered the stored configuration only: no <c>pushPlatforms</c> or
    /// <c>pushOptions</c> keys.
    /// </summary>
    public static NotificationConfiguration ToLogicShape(NotificationConfigurationDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);

        // A copy of the base type: the push fields of the derived class are not carried over.
        var json = JsonSerializer.Serialize<NotificationConfiguration>(detail);
        return JsonSerializer.Deserialize<NotificationConfiguration>(json)!;
    }
}
