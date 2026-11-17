using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Monitor.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Moq;

namespace Monitor.DomainService.Tests.Monitor
{
    public class MonitorSchedulerServiceTests
    {
        private readonly Mock<IMonitorQueueManager> _queue = new();
        private readonly Mock<IMonitorPingService> _ping = new();
        private readonly Mock<IMonitorConfigurationRepoService> _repo = new();
        private readonly Mock<ILogger<MonitorSchedulerService>> _logger = new();
        private readonly Mock<global::Monitor.DomainService.AlertRecipients.Services.IAlertRecipientReconciler> _reconciler = new();

        private MonitorSchedulerService CreateSut() =>
            new(_queue.Object, _ping.Object, _repo.Object, _reconciler.Object, _logger.Object, workerCount: 1);

        /// <summary>Makes the queue mock hold what is enqueued (GetAll, RemoveByItemId, Clear), like the real queue.</summary>
        private List<MonitorQueueTask> BackTheQueue()
        {
            var held = new List<MonitorQueueTask>();
            _queue.Setup(q => q.Enqueue(It.IsAny<MonitorQueueTask>())).Callback<MonitorQueueTask>(t => { lock (held) held.Add(t); });
            _queue.Setup(q => q.GetAll()).Returns(() => { lock (held) return held.ToList(); });
            _queue.Setup(q => q.RemoveByItemId(It.IsAny<string>())).Callback<string>(id => { lock (held) held.RemoveAll(t => t.Config.ItemId == id); });
            _queue.Setup(q => q.Clear()).Callback(() => { lock (held) held.Clear(); });
            return held;
        }

        [Fact]
        public async Task LoadMonitorsFromDatabaseAsync_EnqueuesNewMonitors()
        {
            _repo.Setup(r => r.GetAllConfigurationListAsync()).ReturnsAsync(new List<MonitorConfiguration>
            {
                new() { ItemId = "a", Url = "http://a" },
                new() { ItemId = "b", Url = "http://b" }
            });

            await CreateSut().LoadMonitorsFromDatabaseAsync();

            _queue.Verify(q => q.Enqueue(It.IsAny<MonitorQueueTask>()), Times.Exactly(2));
        }

        [Fact]
        public async Task LoadMonitorsFromDatabaseAsync_SkipsConfigsWithEmptyItemId()
        {
            _repo.Setup(r => r.GetAllConfigurationListAsync()).ReturnsAsync(new List<MonitorConfiguration>
            {
                new() { ItemId = "", Url = "http://a" },
                new() { ItemId = "b", Url = "http://b" }
            });

            await CreateSut().LoadMonitorsFromDatabaseAsync();

            _queue.Verify(q => q.Enqueue(It.IsAny<MonitorQueueTask>()), Times.Once);
        }

        [Fact]
        public async Task LoadMonitorsFromDatabaseAsync_OnSecondLoad_RemovesMonitorsNoLongerActive()
        {
            BackTheQueue();
            var sut = CreateSut();
            _repo.SetupSequence(r => r.GetAllConfigurationListAsync())
                .ReturnsAsync(new List<MonitorConfiguration>
                {
                    new() { ItemId = "a", Url = "http://a" },
                    new() { ItemId = "b", Url = "http://b" }
                })
                .ReturnsAsync(new List<MonitorConfiguration>
                {
                    new() { ItemId = "a", Url = "http://a" }
                });

            await sut.LoadMonitorsFromDatabaseAsync();
            await sut.LoadMonitorsFromDatabaseAsync();

            // "b" dropped out of the active set on the second poll and must be removed from the queue.
            _queue.Verify(q => q.RemoveByItemId("b"), Times.Once);
            // "a" already existed, so it is not enqueued again.
            _queue.Verify(q => q.Enqueue(It.IsAny<MonitorQueueTask>()), Times.Exactly(2));
        }

        [Fact]
        public async Task LoadMonitorsFromDatabaseAsync_FailedRootPoll_KeepsQueuedMonitorsUntilSuccessfulRefresh()
        {
            var sut = CreateSut();
            _repo.SetupSequence(r => r.GetAllConfigurationListAsync())
                .ReturnsAsync(new List<MonitorConfiguration> { new() { ItemId = "a", Url = "http://a" } })
                .ThrowsAsync(new MongoException("root unavailable"))
                .ReturnsAsync(new List<MonitorConfiguration>());

            await sut.LoadMonitorsFromDatabaseAsync();
            await FluentActions.Invoking(() => sut.LoadMonitorsFromDatabaseAsync())
                .Should().ThrowAsync<MongoException>();
            _queue.Verify(q => q.RemoveByItemId("a"), Times.Never);

            await sut.LoadMonitorsFromDatabaseAsync();
            _queue.Verify(q => q.RemoveByItemId("a"), Times.Once);
        }

        [Fact]
        public async Task StartAsync_RunsWorkerLoopAndProcessesDueTasks()
        {
            // A task that is already due should be dequeued and pinged by a worker.
            var dueConfig = new MonitorConfiguration { ItemId = "a", Url = "http://a" };
            var dueTask = new MonitorQueueTask(dueConfig) { NextExecutionTime = DateTime.UtcNow.AddSeconds(-1) };
            _repo.Setup(r => r.GetAllConfigurationListAsync()).ReturnsAsync(new List<MonitorConfiguration> { dueConfig });
            // Behave like a real queue: the task is due once, then the queue is empty. A Peek that
            // always returns a due task keeps the worker in a hot loop that never yields, which can
            // starve the thread pool on a busy CI runner before the fire-and-forget ping runs.
            var dequeued = 0;
            _queue.Setup(q => q.Peek()).Returns(() => Volatile.Read(ref dequeued) == 0 ? dueTask : null);
            _queue.Setup(q => q.Dequeue()).Returns(() =>
            {
                Interlocked.Exchange(ref dequeued, 1);
                return dueTask;
            });
            var pinged = new TaskCompletionSource();
            _ping.Setup(p => p.MonitorPingAsync(It.IsAny<MonitorConfiguration>(), It.IsAny<CancellationToken>()))
                .Callback(() => pinged.TrySetResult())
                .ReturnsAsync(new MonitorPingLog());

            using var cts = new CancellationTokenSource();
            var run = CreateSut().StartAsync(cts.Token);
            await Task.WhenAny(pinged.Task, Task.Delay(TimeSpan.FromSeconds(10)));
            cts.Cancel();

            pinged.Task.IsCompletedSuccessfully.Should().BeTrue();
            _ping.Verify(p => p.MonitorPingAsync(It.IsAny<MonitorConfiguration>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }

        [Fact]
        public async Task StartAsync_PropagatesCancellationFromPollingLoop()
        {
            _repo.Setup(r => r.GetAllConfigurationListAsync()).ReturnsAsync(new List<MonitorConfiguration>());
            _queue.Setup(q => q.Peek()).Returns((MonitorQueueTask)null);
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(150);

            var act = async () => await CreateSut().StartAsync(cts.Token);

            // The polling loop's delay is not guarded, so cancellation surfaces to the caller.
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        [Fact]
        public async Task Concurrent_reloads_queue_each_monitor_once()
        {
            var configs = Enumerable.Range(0, 300).Select(i => new MonitorConfiguration { ItemId = "m" + i, Url = "http://m" + i }).ToList();
            _repo.Setup(r => r.GetAllConfigurationListAsync()).Returns(async () => { await Task.Delay(50); return configs; });
            var held = BackTheQueue();
            var sut = CreateSut();

            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => sut.LoadMonitorsFromDatabaseAsync())));

            held.Should().HaveCount(300);
            _queue.Verify(q => q.Enqueue(It.IsAny<MonitorQueueTask>()), Times.Exactly(300));
        }

        [Fact]
        public async Task A_new_term_starts_from_an_empty_queue()
        {
            _repo.Setup(r => r.GetAllConfigurationListAsync()).ReturnsAsync(new List<MonitorConfiguration>());
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(150);

            await FluentActions.Invoking(() => CreateSut().StartAsync(cts.Token)).Should().ThrowAsync<OperationCanceledException>();

            _queue.Verify(q => q.Clear(), Times.Once);
        }

        [Fact]
        public async Task Pings_get_the_terms_token_and_finish_before_the_term_ends()
        {
            var dueConfig = new MonitorConfiguration { ItemId = "a", Url = "http://a" };
            var dueTask = new MonitorQueueTask(dueConfig) { NextExecutionTime = DateTime.UtcNow.AddSeconds(-1) };
            _repo.Setup(r => r.GetAllConfigurationListAsync()).ReturnsAsync(new List<MonitorConfiguration> { dueConfig });
            var dequeued = 0;
            _queue.Setup(q => q.Peek()).Returns(() => Volatile.Read(ref dequeued) == 0 ? dueTask : null);
            _queue.Setup(q => q.Dequeue()).Returns(() => { Interlocked.Exchange(ref dequeued, 1); return dueTask; });
            var started = new TaskCompletionSource();
            var finished = false;
            _ping.Setup(p => p.MonitorPingAsync(It.IsAny<MonitorConfiguration>(), It.IsAny<CancellationToken>()))
                .Returns<MonitorConfiguration, CancellationToken>(async (_, token) =>
                {
                    started.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, token);
                    }
                    finally
                    {
                        await Task.Delay(100, CancellationToken.None); // a little cleanup after the cancel
                        finished = true;
                    }

                    return new MonitorPingLog();
                });
            using var cts = new CancellationTokenSource();

            var run = CreateSut().StartAsync(cts.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await cts.CancelAsync();
            await FluentActions.Invoking(() => run).Should().ThrowAsync<OperationCanceledException>();

            finished.Should().BeTrue("the ping honoured the term's token and was awaited before the term ended");
        }

        // ---------- Alert recipient reconciliation on the 600-second poll (H19, C24) ----------

        [Fact]
        public async Task PollOnceAsync_ReconcilesBeforeTheReload()
        {
            var calls = new List<string>();
            _reconciler.Setup(r => r.ReconcileAsync()).Callback(() => calls.Add("reconcile")).Returns(Task.CompletedTask);
            _repo.Setup(r => r.GetAllConfigurationListAsync()).Callback(() => calls.Add("reload")).ReturnsAsync(new List<MonitorConfiguration>());

            await CreateSut().PollOnceAsync();

            calls.Should().Equal("reconcile", "reload");
        }

        [Fact]
        public async Task PollOnceAsync_WhenReconcileThrows_StillReloads()
        {
            _reconciler.Setup(r => r.ReconcileAsync()).ThrowsAsync(new InvalidOperationException("kv down"));
            _repo.Setup(r => r.GetAllConfigurationListAsync()).ReturnsAsync(new List<MonitorConfiguration>());

            await CreateSut().PollOnceAsync();

            _repo.Verify(r => r.GetAllConfigurationListAsync(), Times.Once);
        }

        [Fact]
        public async Task PollOnceAsync_WhenTheReloadThrows_DoesNotPropagate()
        {
            _repo.Setup(r => r.GetAllConfigurationListAsync()).ThrowsAsync(new MongoException("db down"));

            var act = () => CreateSut().PollOnceAsync();

            await act.Should().NotThrowAsync();
            _reconciler.Verify(r => r.ReconcileAsync(), Times.Once);
        }
            // ---------- Reload and term start never lose a monitor (M1) ----------

        /// <summary>
        /// A monitor that is active but not queued (the state an interleaved reload and term start could leave) is put
        /// back by the next reload; before, the "updated" branch never enqueued, so it was never pinged again.
        /// </summary>
        [Fact]
        public async Task Reload_queues_an_active_monitor_that_is_missing_from_the_queue()
        {
            var queue = new MonitorQueueManager();
            _repo.Setup(r => r.GetAllConfigurationListAsync()).ReturnsAsync(new List<MonitorConfiguration> { new() { ItemId = "a", Url = "http://a" } });
            var sut = new MonitorSchedulerService(queue, _ping.Object, _repo.Object, _reconciler.Object, _logger.Object, workerCount: 1);
            await sut.LoadMonitorsFromDatabaseAsync();
            queue.Clear();

            await sut.LoadMonitorsFromDatabaseAsync();
            await sut.LoadMonitorsFromDatabaseAsync();

            queue.GetAll().Select(t => t.Config.ItemId).Should().Equal("a");
        }

        /// <summary>
        /// A term start clears the cache and the queue under the load gate: while a reload is between its database read
        /// and its queue writes, the start waits instead of clearing under it.
        /// </summary>
        [Fact]
        public async Task Term_start_waits_for_a_reload_in_progress_before_clearing()
        {
            var queue = new MonitorQueueManager();
            var a = new MonitorConfiguration { ItemId = "a", Url = "http://a" };
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            _repo.Setup(r => r.GetAllConfigurationListAsync()).Returns(async () =>
            {
                if (Interlocked.Increment(ref calls) == 2)
                {
                    entered.TrySetResult();
                    await gate.Task;
                }

                return new List<MonitorConfiguration> { a };
            });
            var sut = new MonitorSchedulerService(queue, _ping.Object, _repo.Object, _reconciler.Object, _logger.Object, workerCount: 1);
            await sut.LoadMonitorsFromDatabaseAsync();
            // Far in the future, so the term's worker never takes it out of the queue during the test.
            queue.Clear();
            queue.Enqueue(new MonitorQueueTask(a) { NextExecutionTime = DateTime.UtcNow.AddHours(1) });

            var reload = sut.LoadMonitorsFromDatabaseAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var cts = new CancellationTokenSource();
            var run = sut.StartAsync(cts.Token);
            await Task.Delay(200);

            queue.GetAll().Select(t => t.Config.ItemId).Should().Equal(["a"], "the start must not clear while the reload holds the gate");

            gate.TrySetResult();
            await reload.WaitAsync(TimeSpan.FromSeconds(5));
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref calls) < 3 && DateTime.UtcNow < deadline) await Task.Delay(20);
            await Task.Delay(100);
            await cts.CancelAsync();
            await FluentActions.Invoking(() => run).Should().ThrowAsync<OperationCanceledException>();

            calls.Should().BeGreaterThanOrEqualTo(3, "the new term loaded after the reload finished (its poll loop may load once more)");
            queue.GetAll().Count(t => t.Config.ItemId == "a").Should().Be(1, "the monitor is queued once");
        }
    }
}
