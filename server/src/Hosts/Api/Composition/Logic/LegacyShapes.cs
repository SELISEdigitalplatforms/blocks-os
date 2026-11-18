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

/// <summary>
/// The body logic's <c>Health/SaveHealth</c> binds: monitor's request plus <c>Emails</c>, which the request of the
/// monitor driver the old logic host used (MonitorDriver.OS 4.1.0) carried. Monitor manages alert recipients on its Alert
/// recipients page since the cut-off and its own <c>SaveHealth</c> ignores an <c>emails</c> property; logic's route keeps
/// declaring and accepting it, so a caller that sends it is not refused and its contract (Swagger) does not change.
/// </summary>
public sealed class LogicSaveHealthConfigurationRequest : global::Monitor.DomainService.Health.Models.SaveHealthConfigurationRequest
{
    public List<string> Emails { get; set; } = [];
}

/// <summary>The body logic's <c>Health/UpdateHealth</c> binds: as <see cref="LogicSaveHealthConfigurationRequest"/>, with the item id.</summary>
public sealed class LogicUpdateHealthConfigurationRequest : global::Monitor.DomainService.Health.Models.UpdateHealthConfigurationRequest
{
    public List<string> Emails { get; set; } = [];
}
