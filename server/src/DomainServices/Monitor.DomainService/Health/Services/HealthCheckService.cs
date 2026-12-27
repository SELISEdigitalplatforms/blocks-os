using Monitor.DomainService.Shared.Utilities;
using Monitor.DomainService.Health.HealthWorkerService;
using Monitor.DomainService.Health.Models;
using Blocks.Genesis.Entities.Monitor;
using Microsoft.Extensions.Logging;
using MongoDB.Bson.IO;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Xml;

namespace Monitor.DomainService.Health.Services
{
    public class HealthCheckService
    {
        private readonly HealthQueueManager _queueManager;
        private readonly HealthConfigurationRepoService _healthConfigurationRepoService;
        private readonly HealthIncidentService _healthIncidentService;
        private readonly IHeartbeatStore _heartbeatStore;
        private readonly ILogger<HealthCheckService> _logger;

        private readonly int _workerCount;

        private readonly ConcurrentDictionary<string, MonitorConfiguration> _activeMonitors = new ConcurrentDictionary<string, MonitorConfiguration>();

        private readonly TimeSpan _pollingInterval = TimeSpan.FromSeconds(600);

        /// <summary>
        /// Shortest wait before a monitor is checked again after "No ping received" or a store failure. Keeps a
        /// monitor with interval + grace of 0 (or a few seconds) from spinning.
        /// </summary>
        internal static readonly TimeSpan MinimumRecheck = TimeSpan.FromSeconds(30);

        /// <summary>One reload at a time: two would both see a monitor as new and queue it twice.</summary>
        private readonly SemaphoreSlim _loadGate = new(1, 1);

        /// <summary>Monitors a worker has taken out of the queue and is checking now. Guarded by the queue lock.</summary>
        private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);

        public HealthCheckService(
            HealthQueueManager queueManager,
            ILogger<HealthCheckService> logger,
            HealthConfigurationRepoService healthConfigurationRepoService,
            HealthIncidentService healthIncidentService,
            IHeartbeatStore heartbeatStore,
            int workerCount = 10)
        {
            _logger = logger;
            _queueManager = queueManager;
            _workerCount = workerCount;
            _healthConfigurationRepoService = healthConfigurationRepoService;
            _healthIncidentService = healthIncidentService;
            _heartbeatStore = heartbeatStore;
        }

        public virtual async Task StartAsync(CancellationToken cancellationToken = default)
        {
            // A new term (Monitor.Worker leader lease) starts from the database, not from what this replica queued in
            // an earlier term: no monitor deleted meanwhile, and no burst of checks from a stale schedule. The clear and
            // the first load run under the load gate, so a reload in progress (a config-changed signal) cannot re-add a
            // monitor to the cache between the clear and its own queue write and leave it unqueued.
            await _loadGate.WaitAsync(cancellationToken);
            try
            {
                _activeMonitors.Clear();
                lock (_queueManager)
                {
                    _queueManager.Clear();
                    _inFlight.Clear();
                }

                await LoadMonitorsCoreAsync();
            }
            finally
            {
                _loadGate.Release();
            }

            var workerTasks = new Task[_workerCount + 1];

            for (int i = 0; i < _workerCount; i++)
            {
                workerTasks[i] = Task.Run(() => WorkerLoopAsync(cancellationToken), cancellationToken);
            }

            workerTasks[_workerCount] = Task.Run(() => PollDatabaseAsync(cancellationToken), cancellationToken);

            try
            {
                await Task.WhenAll(workerTasks);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        private async Task WorkerLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                HealthQueueTask nextTask = null;

                lock (_queueManager)
                {
                    var peeked = _queueManager.Peek();

                    if (peeked != null && peeked.NextExecutionTime <= DateTime.UtcNow)
                    {
                        nextTask = _queueManager.Dequeue();
                        // Held by this worker until it requeues or drops it: a reload must not queue it a second time.
                        _inFlight.Add(nextTask.Config.ItemId);
                    }
                }

                if (nextTask != null)
                {
                    try
                    {
                        // Always the current config: an edit (interval, grace, recipients, name) applies to the next check,
                        // and a monitor deactivated or deleted while its task was out of the queue is dropped.
                        if (!_activeMonitors.TryGetValue(nextTask.Config.ItemId, out var config))
                        {
                            continue;
                        }

                        try
                        {
                            // The ping may have reached another process: the shared store decides, not this queue.
                            var deadline = TimeSpan.FromSeconds(config.IntervalInSeconds + config.GracePeriodInSeconds);
                            DateTimeOffset? lastPing;
                            try
                            {
                                lastPing = await _heartbeatStore.GetLastPingAsync(config.ItemId);
                            }
                            catch (Exception storeError)
                            {
                                // Store unavailable: never raise a "No ping" incident on a guess; look again shortly.
                                _logger.LogError(storeError, "[MonitorScheduler] Heartbeat store unavailable for {ItemId}; retrying", config.ItemId);
                                Requeue(config.ItemId, DateTime.UtcNow + MinimumRecheck);
                                continue;
                            }

                            if (cancellationToken.IsCancellationRequested)
                            {
                                // The term ended (lease lost) while the store answered: the next leader checks it.
                                break;
                            }

                            // Deactivated or deleted while the store answered: nothing to raise, nothing to requeue.
                            if (!_activeMonitors.TryGetValue(config.ItemId, out var current))
                            {
                                continue;
                            }

                            config = current;
                            deadline = TimeSpan.FromSeconds(config.IntervalInSeconds + config.GracePeriodInSeconds);

                            if (lastPing is not null && DateTimeOffset.UtcNow - lastPing.Value < deadline)
                            {
                                Requeue(config.ItemId, lastPing.Value.UtcDateTime + deadline);
                                continue;
                            }

                            // Awaited, and requeued only afterwards: one monitor is never checked twice at once, so one
                            // outage never races itself into two incidents.
                            await _healthIncidentService.CreateIncidentAsync(config);

                            // Check again one deadline later (at least MinimumRecheck). The ping that ends the outage
                            // reaches the Api, whose RequeueByUrl cannot touch this process's queue; the shared store is
                            // what the next check reads. A repeat finds the open incident and adds none.
                            Requeue(config.ItemId, DateTime.UtcNow + (deadline > MinimumRecheck ? deadline : MinimumRecheck));
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError("[MonitorScheduler] Error monitoring {Url}: {ErrorMessage}", config.Url, ex.Message);
                            Requeue(config.ItemId, DateTime.UtcNow + MinimumRecheck);
                        }
                    }
                    finally
                    {
                        // Out of the worker: a reload may queue it again if nothing above did.
                        lock (_queueManager)
                        {
                            _inFlight.Remove(nextTask.Config.ItemId);
                        }
                    }
                }
                else
                {
                    try
                    {
                        await Task.Delay(100, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Puts the monitor back with its current config, unless it was deactivated meanwhile or a reload already
        /// queued it again.
        /// </summary>
        private void Requeue(string itemId, DateTime next)
        {
            lock (_queueManager)
            {
                if (_activeMonitors.TryGetValue(itemId, out var current) && !_queueManager.Contains(itemId))
                {
                    _queueManager.Enqueue(new HealthQueueTask(current) { NextExecutionTime = next });
                }
            }
        }

        private async Task PollDatabaseAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await LoadMonitorsFromDatabaseAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[MonitorScheduler] Polling failed");
                }

                try
                {
                    await Task.Delay(_pollingInterval, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        /// <summary>Reloads the heartbeat cache. Virtual so callers' tests can count reloads.</summary>
        public virtual async Task LoadMonitorsFromDatabaseAsync()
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
            var configs = await _healthConfigurationRepoService.GetAllActiveConfigurationsAsync();

            var activeIds = configs.Select(c => c.ItemId).ToHashSet();

            foreach (var cachedId in _activeMonitors.Keys.ToList())
            {
                if (!activeIds.Contains(cachedId))
                {
                    _activeMonitors.TryRemove(cachedId, out _);

                    lock (_queueManager)
                    {
                        _queueManager.RemoveByItemId(cachedId);
                    }

                    _logger.LogInformation("[MonitorScheduler] Removed inactive monitor: {CachedId}", cachedId);
                }
            }

            foreach (var config in configs)
            {
                if (config == null || string.IsNullOrEmpty(config.ItemId))
                    continue;

                if (_activeMonitors.TryAdd(config.ItemId, config))
                {
                    lock (_queueManager)
                    {
                        if (!_queueManager.Contains(config.ItemId))
                            _queueManager.Enqueue(new HealthQueueTask(config));
                    }

                    _logger.LogInformation("[MonitorScheduler] Added new monitor: {Url}", config.Url);
                }
                else
                {
                    var previous = _activeMonitors[config.ItemId];
                    _activeMonitors[config.ItemId] = config;

                    // A changed deadline reschedules the check; the other fields are read from _activeMonitors at
                    // check time. An active monitor that is neither queued nor being checked by a worker is queued
                    // again, so it is never left unchecked.
                    if (previous.IntervalInSeconds != config.IntervalInSeconds || previous.GracePeriodInSeconds != config.GracePeriodInSeconds)
                    {
                        lock (_queueManager)
                        {
                            _queueManager.RemoveByItemId(config.ItemId);
                            _queueManager.Enqueue(new HealthQueueTask(config));
                        }
                    }
                    else
                    {
                        lock (_queueManager)
                        {
                            if (!_queueManager.Contains(config.ItemId) && !_inFlight.Contains(config.ItemId))
                                _queueManager.Enqueue(new HealthQueueTask(config));
                        }
                    }

                    _logger.LogInformation("[MonitorScheduler] Updated monitor: {Url} with new interval {Interval}s", config.Url, config.IntervalInSeconds + config.GracePeriodInSeconds);
                }
            }
        }

        public async Task HandlePingEventAsync(string itemId)
        {
            if (!string.IsNullOrEmpty(itemId))
            {
                try
                {
                    await _heartbeatStore.RecordPingAsync(itemId, DateTimeOffset.UtcNow);
                }
                catch (Exception ex)
                {
                    // The ping is still accepted, as before the shared store existed. Only the type is logged:
                    // a store exception can carry the connection string.
                    _logger.LogWarning("[HealthCheck] Heartbeat store unavailable for {ItemId}; ping kept in this process only ({ErrorType})", LogValue.Clean(itemId), ex.GetType().Name);
                }
            }

            RequeueByUrl(itemId);

            _ = Task.Run(async () =>
            {
                try
                {
                    await _healthIncidentService.HandleIncidentAsync(itemId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[HealthCheck] Failed to handle ping event for {ItemId}", LogValue.Clean(itemId));
                }
            });
        }

        public void RequeueByUrl(string itemId)
        {
            if (string.IsNullOrEmpty(itemId))
            {
                _logger.LogWarning("[MonitorScheduler] RequeueByUrl called with empty URL.");
                return;
            }

            lock (_queueManager)
            {
                var allTasks = _queueManager.GetAll().ToList();
                var taskToRequeue = allTasks.FirstOrDefault(t => t.Config.ItemId == itemId);

                if (taskToRequeue is not null)
                {
                    _queueManager.RemoveByItemId(itemId);
                }
                if (_activeMonitors.TryGetValue(itemId, out var updatedConfig))
                {
                    var newTask = new HealthQueueTask(updatedConfig);
                    _queueManager.Enqueue(newTask);
                }
            }
        }
    }
}
