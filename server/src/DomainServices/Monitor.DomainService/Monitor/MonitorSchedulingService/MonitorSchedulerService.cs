using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.AlertRecipients.Services;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace Monitor.DomainService.Monitor.Services
{
    public class MonitorSchedulerService: IMonitorSchedulerService
    {
        private readonly IMonitorQueueManager _queueManager;
        private readonly IMonitorPingService _pingService;
        private readonly IMonitorConfigurationRepoService _monitorConfigurationRepoService;
        private readonly IAlertRecipientReconciler _alertRecipientReconciler;
        private readonly ILogger<MonitorSchedulerService> _logger;

        private readonly int _workerCount;

        private readonly ConcurrentDictionary<string, MonitorConfiguration> _activeMonitors = new ConcurrentDictionary<string, MonitorConfiguration>();

        private readonly TimeSpan _pollingInterval = TimeSpan.FromSeconds(600);

        /// <summary>One reload at a time: two would both see a monitor as new and queue it twice.</summary>
        private readonly SemaphoreSlim _loadGate = new(1, 1);

        /// <summary>Pings started in the current term; awaited (bounded) before the term ends.</summary>
        private readonly ConcurrentDictionary<Task, byte> _inFlight = new();

        /// <summary>How long a stopping term waits for its pings, which honour the term's token.</summary>
        internal static readonly TimeSpan InFlightStopWait = TimeSpan.FromSeconds(2);

        public MonitorSchedulerService(
            IMonitorQueueManager queueManager,
            IMonitorPingService pingService,
            IMonitorConfigurationRepoService monitorConfigurationRepoService,
            IAlertRecipientReconciler alertRecipientReconciler,
            ILogger<MonitorSchedulerService> logger,
            int workerCount = 10)
        {
            _logger = logger;
            _queueManager = queueManager;
            _pingService = pingService;
            _monitorConfigurationRepoService = monitorConfigurationRepoService;
            _alertRecipientReconciler = alertRecipientReconciler;
            _workerCount = workerCount;
        }

        private void WithQueueLock(Action action) { lock (_queueManager) action(); }

        /// <summary>Call under the queue lock. Uses only existing interface members (no new member for implementers).</summary>
        private bool IsQueued(string itemId) => (_queueManager.GetAll() ?? []).Any(t => t.Config.ItemId == itemId);

        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            // A new term (Monitor.Worker leader lease) starts from the database, not from what this replica queued in
            // an earlier term: no burst of pings from a stale schedule.
            // The clear and the first load run under the load gate, so a reload in progress (a config-changed signal)
            // cannot re-add a monitor to the cache between the clear and its own queue write and leave it unqueued.
            await _loadGate.WaitAsync(cancellationToken);
            try
            {
                _activeMonitors.Clear();
                WithQueueLock(() => _queueManager.Clear());
                await LoadMonitorsCoreAsync();
            }
            finally
            {
                _loadGate.Release();
            }

            try
            {

                var workerTasks = new Task[_workerCount + 1];

                for (int i = 0; i < _workerCount; i++)
                {
                    workerTasks[i] = Task.Run(() => WorkerLoopAsync(cancellationToken), cancellationToken);
                }

                workerTasks[_workerCount] = Task.Run(() => PollDatabaseAsync(cancellationToken), cancellationToken);

                await Task.WhenAll(workerTasks);
            }
            finally
            {
                // Pings of this term honour its token; wait (bounded) so none outlives the term into the next leader's.
                var pending = _inFlight.Keys.ToArray();
                if (pending.Length > 0)
                {
                    try
                    {
                        await Task.WhenAll(pending).WaitAsync(InFlightStopWait);
                    }
                    catch (Exception)
                    {
                        // Cancelled or failed pings, or the bound reached: the term is over either way.
                    }
                }
            }
        }

        private void StartPing(MonitorConfiguration config, CancellationToken cancellationToken)
        {
            var ping = Task.Run(() => _pingService.MonitorPingAsync(config, cancellationToken), CancellationToken.None);
            _inFlight.TryAdd(ping, 0);
            _ = ping.ContinueWith(t =>
            {
                _inFlight.TryRemove(t, out _);
                if (t.IsFaulted && !cancellationToken.IsCancellationRequested)
                    _logger.LogError(t.Exception!.GetBaseException(), "[MonitorScheduler] Ping failed for {Url}", config.Url);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private async Task WorkerLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    MonitorQueueTask nextTask = null;

                    WithQueueLock(() =>
                    {
                        var peeked = _queueManager.Peek();
                        if (peeked != null && peeked.NextExecutionTime <= DateTime.UtcNow)
                            nextTask = _queueManager.Dequeue();
                    });

                    if (nextTask != null)
                    {
                        try
                        {
                            StartPing(nextTask.Config, cancellationToken);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError("[MonitorScheduler] Error monitoring {Url}: {ErrorMessage}", nextTask.Config.Url, ex.Message);
                        }

                        // Unless a reload queued it again meanwhile (it was out of the queue while being pinged).
                        WithQueueLock(() =>
                        {
                            if (_activeMonitors.TryGetValue(nextTask.Config.ItemId, out var updatedConfig) && !IsQueued(updatedConfig.ItemId))
                                _queueManager.Enqueue(new MonitorQueueTask(updatedConfig));
                        });
                    }
                    else
                    {
                        await Task.Delay(100, cancellationToken);
                    }
                }
            }
            catch (TaskCanceledException)
            {
                // Graceful exit on cancellation
            }
        }

        private async Task PollDatabaseAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await PollOnceAsync();

                await Task.Delay(_pollingInterval, cancellationToken);
            }
        }

        /// <summary>
        /// One poll: first give monitors created elsewhere (blocks-release) their "All monitors" people, so a lost
        /// refresh message is corrected within one poll (H19); then reload. A reconcile failure never stops the reload.
        /// </summary>
        public async Task PollOnceAsync()
        {
            string? reconcileErrorType = null;
            try
            {
                await _alertRecipientReconciler.ReconcileAsync();
            }
            catch (Exception ex)
            {
                // Only the type name leaves the catch: the exception itself is never logged (C20).
                reconcileErrorType = ex.GetType().Name;
            }

            if (reconcileErrorType is not null)
                _logger.LogError("[MonitorScheduler] Alert recipient reconciliation failed: {ErrorType}", reconcileErrorType);

            try
            {
                await LoadMonitorsFromDatabaseAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[MonitorScheduler] Polling failed");
            }
        }

        public async Task LoadMonitorsFromDatabaseAsync()
        {
            await _loadGate.WaitAsync();
            try
            {
                await LoadMonitorsCoreAsync();
            }
            finally
            {
                _loadGate.Release();
            }
        }

        private async Task LoadMonitorsCoreAsync()
        {
            var configs = await _monitorConfigurationRepoService.GetAllConfigurationListAsync();

            var activeIds = configs.Select(c => c.ItemId).ToHashSet();

            foreach (var cachedId in _activeMonitors.Keys.ToList())
            {
                if (!activeIds.Contains(cachedId))
                {
                    _activeMonitors.TryRemove(cachedId, out _);
                    WithQueueLock(() => _queueManager.RemoveByItemId(cachedId));
                    _logger.LogInformation("[MonitorScheduler] Removed inactive monitor: {CachedId}", cachedId);
                }
            }

            foreach (var config in configs)
            {
                if (config == null || string.IsNullOrEmpty(config.ItemId))
                    continue;

                var isNew = _activeMonitors.TryAdd(config.ItemId, config);
                if (!isNew)
                    _activeMonitors[config.ItemId] = config;

                if (isNew)
                {
                    WithQueueLock(() => _queueManager.Enqueue(new MonitorQueueTask(config)));
                    _logger.LogInformation("[MonitorScheduler] Added new monitor: {Url}", config.Url);
                }
                else
                {
                    // An active monitor missing from the queue (an interleaved term start, or a lost requeue) is queued
                    // again, so it is never left unpinged.
                    WithQueueLock(() =>
                    {
                        if (!IsQueued(config.ItemId))
                            _queueManager.Enqueue(new MonitorQueueTask(config));
                    });
                    _logger.LogInformation("[MonitorScheduler] Updated monitor: {Url} with new interval {Interval}s", config.Url, config.IntervalInSeconds);
                }
            }
        }

    }
}
