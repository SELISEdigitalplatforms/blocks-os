using System.Diagnostics.CodeAnalysis;

namespace Monitor.Worker;

/// <summary>
/// The one line that says where customers' URLs and heartbeats are checked. The checks must run in exactly one place.
/// </summary>
internal static class MonitorChecksSwitch
{
    /// <summary>
    /// <c>false</c>: this worker runs the checks. <c>true</c>: the standalone monitor service (repo blocks-monitor) runs
    /// them, and this worker only keeps the "All monitors" alert recipients up to date and sends the in-app notifications.
    /// <list type="bullet">
    /// <item>To <c>true</c>: deploy this version first, then set <c>Checks__LiveProjects</c> in the standalone service.</item>
    /// <item>Back to <c>false</c>, and before any rollback to a version from before the switch: empty
    /// <c>Checks__LiveProjects</c> there first, wait until none of its old pods is left, then deploy.</item>
    /// </list>
    /// The value is the same in every environment this version reaches, so with <c>true</c> the standalone service must
    /// be ready in each of them.
    /// </summary>
    [SuppressMessage("Performance", "CA1802", Justification = "A const would make the other mode unreachable code.")]
    [SuppressMessage("Performance", "CA1805", Justification = "The value is the switch, so it is written out.")]
    public static readonly bool ChecksRunInStandaloneMonitor = false;
}
