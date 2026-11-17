using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DataAccess.InternalService.Notifications;

public static class LogicNotificationsExtensions
{
    /// <summary>
    /// TEMPORARY (stage B replaces it with the merged <c>Blocks.DataAccess.Notifications.IBuiltInNotificationSender</c>).
    /// Logic's sender: it publishes through the Genesis INotificationPublisher, so the host must also call
    /// AddBlocksNotifications(). Data access itself is <c>AddBlocksDataAccessOnce()</c>, the one registration.
    /// </summary>
    public static IServiceCollection AddLogicBuiltInNotificationSender(this IServiceCollection services)
    {
        services.TryAddSingleton<IBuiltInNotificationSender, BuiltInNotificationSender>();
        return services;
    }
}
