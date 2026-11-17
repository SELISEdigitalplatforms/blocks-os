using Blocks.Genesis.DataAccess;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Blocks.DataAccess.Notifications;

namespace Blocks.DataAccess;

public static class BlocksDataAccessExtensions
{
    /// <summary>
    /// Registers the Genesis resolver, <see cref="IBlocksDataAccess"/> and <see cref="IBuiltInNotificationSender"/>. Safe to call from every os module:
    /// the second call does nothing (AddBlocksDataAccess itself is not idempotent).
    /// </summary>
    public static IServiceCollection AddBlocksDataAccessOnce(this IServiceCollection services)
    {
        // Every os module that calls this can send built-in notifications.
        services.TryAddSingleton<IBuiltInNotificationSender, BuiltInNotificationSender>();

        if (services.Any(d => d.ServiceType == typeof(IBlocksDataAccess)))
        {
            return services;
        }

        services.AddBlocksDataAccess();
        services.AddSingleton<IAccessPrincipalAccessor, BlocksContextPrincipalAccessor>();
        services.AddSingleton<IBlocksDataAccess, BlocksDataAccess>();
        return services;
    }
}
