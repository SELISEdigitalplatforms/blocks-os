using Blocks.Genesis;
using Blocks.Genesis.Entities.Monitor;

namespace Monitor.DomainService.Shared.Utilities
{
    /// <summary>
    /// Keeps monitor reads inside the caller's own project. The project key and monitor id in a request are
    /// chosen by the caller, so they are checked against the tenant of the signed-in caller, never trusted.
    /// When the caller's tenant is unknown (system and background work, no signed-in user) nothing is refused,
    /// so internal flows keep working.
    /// </summary>
    public static class MonitorTenantAccess
    {
        /// <summary>The tenant of the signed-in caller, or null when there is none.</summary>
        public static string? CallerTenantId()
        {
            try
            {
                return BlocksContext.GetContext()?.TenantId;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// True when <paramref name="projectKey"/> is not the caller's own project (ordinal). An empty key counts
        /// as foreign for a signed-in caller.
        /// </summary>
        public static bool IsForeignProject(string? projectKey)
        {
            var callerTenantId = CallerTenantId();
            return !string.IsNullOrEmpty(callerTenantId)
                && !string.Equals(callerTenantId, projectKey, StringComparison.Ordinal);
        }

        /// <summary>
        /// True when <paramref name="monitor"/> belongs to another project. Infrastructure and Blocks services
        /// monitors are listed to every project, so reading them is never refused here. A monitor without a
        /// tenant is not refused either.
        /// </summary>
        public static bool IsHiddenFromCaller(MonitorConfiguration monitor)
        {
            if (ManagedMonitors.IsManagedByBlocks(monitor.EffectiveMonitorSourceType))
                return false;

            var callerTenantId = CallerTenantId();
            return !string.IsNullOrEmpty(callerTenantId)
                && !string.IsNullOrEmpty(monitor.TenantId)
                && !string.Equals(callerTenantId, monitor.TenantId, StringComparison.Ordinal);
        }
    }
}
