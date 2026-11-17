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
            await LoadMonitorsFromDatabaseAsync();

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
                    }
                }

                if (nextTask != null)
                {
                    try
                    {
                        // The ping may have reached another process: the shared store decides, not this queue.
                        var deadline = TimeSpan.FromSeconds(nextTask.Config.IntervalInSeconds + nextTask.Config.GracePeriodInSeconds);
                        DateTimeOffset? lastPing;
                        try
                        {
                            lastPing = await _heartbeatStore.GetLastPingAsync(nextTask.Config.ItemId);
                        }
                        catch (Exception storeError)
                        {
                            // Store unavailable: never raise a "No ping" incident on a guess; look again shortly.
                            _logger.LogError(storeError, "[MonitorScheduler] Heartbeat store unavailable for {ItemId}; retrying", nextTask.Config.ItemId);
                            lock (_queueManager)
                            {
                                _queueManager.Enqueue(new HealthQueueTask(nextTask.Config) { NextExecutionTime = DateTime.UtcNow.AddSeconds(30) });
                            }
                            continue;
                        }
                        if (lastPing is not null && DateTimeOffset.UtcNow - lastPing.Value < deadline)
                        {
                            lock (_queueManager)
                            {
                                _queueManager.Enqueue(new HealthQueueTask(nextTask.Config)
                                {
                                    NextExecutionTime = lastPing.Value.UtcDateTime + deadline
                                });
                            }
                            continue;
                        }

                        _ = _healthIncidentService.CreateIncidentAsync(nextTask.Config);

                        // Check again one deadline later. The ping that ends the outage reaches the Api, whose
                        // RequeueByUrl cannot touch this process's queue; the shared store is what the next check
                        // reads. A repeat finds the open incident and adds none.
                        lock (_queueManager)
                        {
                            _queueManager.Enqueue(new HealthQueueTask(nextTask.Config)
                            {
                                NextExecutionTime = DateTime.UtcNow + deadline
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError("[MonitorScheduler] Error monitoring {Url}: {ErrorMessage}", nextTask.Config.Url, ex.Message);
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

                if (!_activeMonitors.TryGetValue(config.ItemId, out var existing))
                {
                    _activeMonitors[config.ItemId] = config;

                    lock (_queueManager)
                    {
                        var task = new HealthQueueTask(config);
                        _queueManager.Enqueue(task);
                    }

                    _logger.LogInformation("[MonitorScheduler] Added new monitor: {Url}", config.Url);
                }
                else
                {
                    _activeMonitors[config.ItemId] = config;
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
                    _logger.LogWarning("[HealthCheck] Heartbeat store unavailable for {ItemId}; ping kept in this process only ({ErrorType})", itemId, ex.GetType().Name);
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
                    _logger.LogError(ex, "[HealthCheck] Failed to handle ping event for {ItemId}", itemId);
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
