using Blocks.Distributed;
using Blocks.Genesis;
using Monitor.DomainService.Shared.Entity;

namespace Monitor.Worker.Consumers;

/// <summary>
/// <c>blocks_alert_monitor_config_update_listener</c>: a monitor was saved, updated or deleted. Whichever replica takes
/// the message tells the leader (signal <see cref="MonitorLeaderService.ConfigChangedChannel"/>), which reconciles alert
/// recipients and reloads both loops at once (<see cref="MonitorLeaderService.ReloadAsync"/>). The old consumer did
/// that work itself, in whichever process took the message.
/// <para>
/// A signal is delivered at most once. If Redis is down the message is still accepted, as before (the old consumer
/// never failed a message): the leader's own poll picks the change up within its interval.
/// </para>
/// </summary>
public sealed partial class MonitorConfigurationUpdateConsumer(IClusterSignal signal, ILogger<MonitorConfigurationUpdateConsumer> logger)
    : IConsumer<MonitorConfigurationUpdateQueue>
{
    public async Task Consume(MonitorConfigurationUpdateQueue context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            await signal.PublishAsync(MonitorLeaderService.ConfigChangedChannel, context.MonitorId ?? string.Empty).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A failed signal must not fail the message, as the old consumer never did.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // Only the type: a Redis exception can carry the connection string.
            LogSignalFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not signal the monitor leader to reload ({ErrorType}); its poll will pick the change up")]
    private static partial void LogSignalFailed(ILogger logger, string errorType);
}
