using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Blocks.FunctionRunner.SecretStore
{
    /// <summary>
    /// Stops the runner when the Mongo client behind the secret store is dead, so systemd
    /// (<c>Restart=always</c>) starts a fresh process with fresh clients.
    /// <para>
    /// Why (prod, 2026-12-08): after a one-minute VPN drop the Genesis / Secrets Mongo clients
    /// stayed at <c>Type : "Standalone", State : "Disconnected", Servers : []</c> for more than
    /// three hours, until someone restarted the service by hand. The connection string names one
    /// host without <c>directConnection</c>, so the driver runs a multi-server cluster. Once that
    /// cluster has typed itself Standalone, a heartbeat it does not accept as standalone removes
    /// the only server (<c>MultiServerCluster</c>: "not valid for cluster type Standalone"), and
    /// a non-SRV cluster never adds servers back. Every later call times out selecting a server,
    /// for the life of the process. The clients are private to the Genesis and Secrets packages,
    /// so the runner cannot rebuild them. It can only restart.
    /// </para>
    /// <para>
    /// Two triggers, both evaluated on secret-store outcomes:
    /// <list type="bullet">
    /// <item><b>Terminal</b>: at least <see cref="TerminalThreshold"/> server-selection timeouts
    /// that report an empty server list within <see cref="TerminalWindow"/>, and no successful
    /// lookup in that window. That state never heals, so the network state does not matter.</item>
    /// <item><b>Stuck</b>: nothing but failures for <see cref="StuckWindow"/> (at least
    /// <see cref="StuckMinFailures"/> of them). This covers dead-client shapes this class does
    /// not recognise. In a genuine long outage it restarts the runner once per window. Runs are
    /// deferred, not failed, while the store is unreachable, and in-flight runs drain on stop,
    /// so the cost is a restart.</item>
    /// </list>
    /// The stop happens once per process. The exit code is non-zero so the restart is visible in
    /// <c>systemctl status</c>.
    /// </para>
    /// </summary>
    public sealed class MongoClientWatchdog
    {
        internal const int ExitCode = 75; // EX_TEMPFAIL

        internal static readonly TimeSpan TerminalWindow = TimeSpan.FromMinutes(2);
        internal const int TerminalThreshold = 3;
        internal static readonly TimeSpan StuckWindow = TimeSpan.FromMinutes(10);
        internal const int StuckMinFailures = 10;

        private readonly IHostApplicationLifetime _lifetime;
        private readonly ILogger<MongoClientWatchdog> _logger;
        private readonly TimeProvider _time;
        private readonly object _gate = new();
        private readonly Queue<DateTimeOffset> _terminal = new();
        private readonly DateTimeOffset _startedAt;
        private DateTimeOffset? _lastSuccess;
        private DateTimeOffset? _failingSince;
        private int _failuresSinceSuccess;
        private int _stopped;

        public MongoClientWatchdog(IHostApplicationLifetime lifetime, ILogger<MongoClientWatchdog> logger)
            : this(lifetime, logger, TimeProvider.System)
        {
        }

        internal MongoClientWatchdog(IHostApplicationLifetime lifetime, ILogger<MongoClientWatchdog> logger, TimeProvider time)
        {
            _lifetime = lifetime;
            _logger = logger;
            _time = time;
            _startedAt = time.GetUtcNow();
        }

        /// <summary>Whether the watchdog has asked the host to stop.</summary>
        public bool Stopped => Volatile.Read(ref _stopped) == 1;

        /// <summary>A secret-store call completed (values or a definite answer such as access denied).</summary>
        public void RecordSuccess()
        {
            lock (_gate)
            {
                _lastSuccess = _time.GetUtcNow();
                _failingSince = null;
                _failuresSinceSuccess = 0;
                _terminal.Clear();
            }
        }

        /// <summary>A secret-store call failed because the store could not be reached.</summary>
        public void RecordFailure(Exception? exception)
        {
            string? reason = null;
            lock (_gate)
            {
                var now = _time.GetUtcNow();
                _failingSince ??= now;
                _failuresSinceSuccess++;

                if (IsTerminal(exception))
                {
                    _terminal.Enqueue(now);
                    while (_terminal.Count > 0 && now - _terminal.Peek() > TerminalWindow) _terminal.Dequeue();
                    var noRecentSuccess = _lastSuccess is null || now - _lastSuccess.Value > TerminalWindow;
                    if (_terminal.Count >= TerminalThreshold && noRecentSuccess)
                    {
                        reason = $"{_terminal.Count} Mongo server-selection timeouts with an empty server list "
                            + $"in {TerminalWindow.TotalMinutes:0} min; the driver does not recover from that state";
                    }
                }

                if (reason is null
                    && _failuresSinceSuccess >= StuckMinFailures
                    && now - _failingSince.Value >= StuckWindow
                    && now - _startedAt >= StuckWindow)
                {
                    reason = $"the secret store has failed {_failuresSinceSuccess} times in a row for "
                        + $"{(now - _failingSince.Value).TotalMinutes:0} min with no successful lookup";
                }
            }

            if (reason is not null) Stop(reason);
        }

        private void Stop(string reason)
        {
            if (Interlocked.Exchange(ref _stopped, 1) == 1) return;
            _logger.LogCritical(
                "Restarting the runner: {Reason}. Queued runs stay queued; systemd starts a fresh process.", reason);
            Environment.ExitCode = ExitCode;
            _lifetime.StopApplication();
        }

        /// <summary>
        /// The MongoDB driver's server-selection timeout for a cluster that has no servers left,
        /// for example <c>Client view of cluster state is { ClusterId : "2", Type : "Standalone",
        /// State : "Disconnected", Servers : [] }</c>. Searched through inner and aggregate exceptions.
        /// </summary>
        internal static bool IsTerminal(Exception? exception)
        {
            for (var depth = 0; exception is not null && depth < 16; depth++)
            {
                if (exception is AggregateException aggregate)
                {
                    foreach (var inner in aggregate.InnerExceptions)
                    {
                        if (IsTerminal(inner)) return true;
                    }
                }

                if (exception is TimeoutException
                    && exception.Message.Contains("selecting a server", StringComparison.Ordinal)
                    && exception.Message.Contains("Servers : []", StringComparison.Ordinal))
                {
                    return true;
                }

                exception = exception.InnerException;
            }
            return false;
        }
    }
}
