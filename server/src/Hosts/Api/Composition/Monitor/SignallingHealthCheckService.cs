using Blocks.Distributed;
using Monitor.DomainService.Health;
using Monitor.DomainService.Health.HealthWorkerService;
using Monitor.DomainService.Health.Services;
using Monitor.DomainService.Shared.Utilities;

namespace Api.Composition.Monitor;

/// <summary>
/// The Api's <see cref="HealthCheckService"/>. The Api takes pings (<see cref="HealthCheckService.HandlePingEventAsync"/>)
/// but never runs the checker; Monitor.Worker's leader does. So the reload that <c>HealthConfigurationService</c> asks
/// for after a heartbeat config is saved, updated or deleted is sent to the leader as the signal
/// <see cref="ConfigChangedChannel"/> (design §9.2). If Redis is down the change still lands within the leader's
/// own poll.
/// </summary>
public sealed partial class SignallingHealthCheckService(
    HealthQueueManager queueManager,
    ILogger<HealthCheckService> logger,
    HealthConfigurationRepoService healthConfigurationRepoService,
    HealthIncidentService healthIncidentService,
    IHeartbeatStore heartbeatStore,
    IClusterSignal signal)
    : HealthCheckService(queueManager, logger, healthConfigurationRepoService, healthIncidentService, heartbeatStore)
{
    /// <summary>Monitor.Worker's <c>MonitorLeaderService.ConfigChangedChannel</c>.</summary>
    public const string ConfigChangedChannel = MonitorConstants.ConfigChangedChannel;

    private readonly ILogger _logger = logger;

    /// <summary>The checker runs in Monitor.Worker; there is nothing to run here.</summary>
    public override Task StartAsync(CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("The heartbeat checker runs only in Monitor.Worker, under its leader lease.");

    public override async Task LoadMonitorsFromDatabaseAsync()
    {
        try
        {
            await signal.PublishAsync(ConfigChangedChannel, "health").ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The config change itself succeeded; the leader's poll still picks it up.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // Only the type: a Redis exception can carry the connection string.
            LogSignalFailed(_logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not signal the monitor leader to reload heartbeat configs ({ErrorType}); its poll will pick the change up")]
    private static partial void LogSignalFailed(ILogger logger, string errorType);
}
