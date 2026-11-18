using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using Monitor.DomainService.Shared.Services;
using Monitor.DomainService.Alert.Entities;
using Monitor.DomainService.Alert.Services;
using Monitor.DomainService.Health.HealthWorkerService;
using Monitor.DomainService.Health.Models;
using Monitor.DomainService.Health;
using Monitor.DomainService.Health.Services;
using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Shared.Models;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Moq;
using Monitor.DomainService.Tests.Utilities;

namespace Monitor.DomainService.Tests.Health
{
    public class HealthCheckServiceTests
    {
        private readonly HealthQueueManager _queue = new();

        private readonly InMemoryHeartbeatStore _heartbeats = new();

        private HealthCheckService Build(Mock<IMongoCollection<MonitorConfiguration>> configColl, IEnumerable<MonitorIncident> incidents = null, IHeartbeatStore store = null, global::Monitor.DomainService.Shared.DataAccess.IMonitorDataAccess access = null)
        {
            var db = new MongoMocks.DbBuilder()
                .With(configColl)
                .With(incidents ?? new List<MonitorIncident>())
                .With(new List<ProjectPeople>())
                .With(new List<EmailTemplate>())
                .With(new List<MailServerConfiguration>());
            var secret = MongoMocks.BlocksSecret().Object;

            var healthRepo = new HealthConfigurationRepoService(new Mock<ILogger<HealthConfigurationRepoService>>().Object, db.Provider, secret, access ?? PassThroughMonitorDataAccess.Instance);
            var alertRepo = new AlertRepoService(db.Provider, secret);
            var email = new EmailAlertService(new Mock<ILogger<EmailAlertService>>().Object, alertRepo, AlertMailTestDoubles.PasswordResolver());
            var http = new Mock<IHttpHelperServices>();
            http.Setup(h => h.MakeHttpRequest<NotificationResponse>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<HttpMethod>(),
                    It.IsAny<object>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<string>()))
                .ReturnsAsync((new NotificationResponse { IsSuccess = true }, new HttpResponseMessage(HttpStatusCode.OK)));
            var notification = new NotificationAlertService(new Mock<ILogger<NotificationAlertService>>().Object, http.Object,
                new Mock<ICryptoService>().Object, new Mock<ITenants>().Object, alertRepo, new Mock<IConfiguration>().Object);
            _incidents = new RecordingIncidents(db.Provider, healthRepo, email, notification, secret);

            return new HealthCheckService(_queue, new Mock<ILogger<HealthCheckService>>().Object, healthRepo, _incidents, store ?? _heartbeats, workerCount: 1);
        }

        private RecordingIncidents _incidents = null!;

        /// <summary>The real incident service, recording what the checker asks it to create.</summary>
        private sealed class RecordingIncidents(IDbContextProvider provider, HealthConfigurationRepoService repo,
            EmailAlertService email, NotificationAlertService notification, IBlocksSecret secret)
            : HealthIncidentService(new Mock<ILogger<HealthIncidentService>>().Object, provider, repo, email, notification, secret, PassThroughMonitorDataAccess.Instance)
        {
            public System.Collections.Concurrent.ConcurrentQueue<MonitorConfiguration> Created { get; } = new();

            public TimeSpan Delay { get; set; }

            private int _inFlight;
            public int MaxInFlight;

            public override async Task CreateIncidentAsync(MonitorConfiguration config)
            {
                var now = Interlocked.Increment(ref _inFlight);
                if (now > MaxInFlight) MaxInFlight = now;
                Created.Enqueue(config);
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay);
                Interlocked.Decrement(ref _inFlight);
            }
        }

        private static MonitorConfiguration Heartbeat(string id, int interval = 60, int grace = 10, params string[] emails) => new()
        {
            ItemId = id, Url = "http://" + id, Name = id, IsActive = true, IntervalInSeconds = interval, GracePeriodInSeconds = grace,
            MonitorConfigurationType = MonitorConfigurationTypes.InboundPing, Emails = [.. emails],
        };

        /// <summary>Makes a loaded monitor due now (the queue's own schedule would take a whole interval).</summary>
        private void ForceDue(string itemId)
        {
            lock (_queue)
            {
                var task = _queue.GetAll().Single(t => t.Config.ItemId == itemId);
                _queue.RemoveByItemId(itemId);
                _queue.Enqueue(new HealthQueueTask(task.Config) { NextExecutionTime = DateTime.UtcNow.AddSeconds(-1) });
            }
        }

        private async Task<Task> StartLoadedAsync(HealthCheckService sut, CancellationToken token, params string[] ids)
        {
            var run = sut.StartAsync(token);
            (await WaitUntilAsync(() => ids.All(id => _queue.GetAll().Any(t => t.Config.ItemId == id)), TimeSpan.FromSeconds(5)))
                .Should().BeTrue("the monitors are loaded");
            return run;
        }

        private static async Task StopAsync(CancellationTokenSource cts, Task run)
        {
            await cts.CancelAsync();
            await Task.WhenAny(run, Task.Delay(5000));
        }

        [Fact]
        public async Task LoadMonitorsFromDatabaseAsync_EnqueuesActiveInboundMonitors()
        {
            var coll = MongoMocks.Collection(new List<MonitorConfiguration>
            {
                new() { ItemId = "a", IsActive = true, MonitorConfigurationType = MonitorConfigurationTypes.InboundPing },
                new() { ItemId = "b", IsActive = true, MonitorConfigurationType = MonitorConfigurationTypes.InboundPing }
            });

            await Build(coll).LoadMonitorsFromDatabaseAsync();

            _queue.GetAll().Should().HaveCount(2);
        }

        [Fact]
        public async Task LoadMonitorsFromDatabaseAsync_RemovesMonitorsThatBecameInactive()
        {
            var coll = MongoMocks.Collection(new List<MonitorConfiguration>());
            coll.SetupSequence(c => c.FindAsync(It.IsAny<FilterDefinition<MonitorConfiguration>>(),
                    It.IsAny<FindOptions<MonitorConfiguration, MonitorConfiguration>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(MongoMocks.Cursor(new List<MonitorConfiguration> { new() { ItemId = "a" }, new() { ItemId = "b" } }).Object)
                .ReturnsAsync(MongoMocks.Cursor(new List<MonitorConfiguration> { new() { ItemId = "a" } }).Object);
            var sut = Build(coll);

            await sut.LoadMonitorsFromDatabaseAsync();
            await sut.LoadMonitorsFromDatabaseAsync();

            _queue.GetAll().Should().ContainSingle(t => t.Config.ItemId == "a");
        }

        [Fact]
        public async Task LoadMonitorsFromDatabaseAsync_FailedRootPoll_KeepsHeartbeatQueueUntilSuccessfulRefresh()
        {
            var coll = MongoMocks.Collection(new List<MonitorConfiguration>());
            coll.SetupSequence(c => c.FindAsync(It.IsAny<FilterDefinition<MonitorConfiguration>>(),
                    It.IsAny<FindOptions<MonitorConfiguration, MonitorConfiguration>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(MongoMocks.Cursor(new List<MonitorConfiguration> { new() { ItemId = "a" } }).Object)
                .ThrowsAsync(new MongoException("root unavailable"))
                .ReturnsAsync(MongoMocks.Cursor(new List<MonitorConfiguration>()).Object);
            var sut = Build(coll);

            await sut.LoadMonitorsFromDatabaseAsync();
            await FluentActions.Invoking(() => sut.LoadMonitorsFromDatabaseAsync())
                .Should().ThrowAsync<MongoException>();
            _queue.GetAll().Should().ContainSingle(t => t.Config.ItemId == "a");

            await sut.LoadMonitorsFromDatabaseAsync();
            _queue.GetAll().Should().BeEmpty();
        }

        [Fact]
        public void RequeueByUrl_WhenItemIdEmpty_DoesNothing()
        {
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration>()));

            sut.RequeueByUrl("");

            _queue.HasTasks().Should().BeFalse();
        }

        [Fact]
        public async Task RequeueByUrl_ForKnownMonitor_KeepsItQueued()
        {
            var coll = MongoMocks.Collection(new List<MonitorConfiguration>
            {
                new() { ItemId = "a", IsActive = true, MonitorConfigurationType = MonitorConfigurationTypes.InboundPing }
            });
            var sut = Build(coll);
            await sut.LoadMonitorsFromDatabaseAsync();

            sut.RequeueByUrl("a");

            _queue.GetAll().Should().ContainSingle(t => t.Config.ItemId == "a");
        }

        [Fact]
        public async Task HandlePingEvent_DoesNotThrow()
        {
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration>()));

            var act = async () => await sut.HandlePingEventAsync("a");

            await act.Should().NotThrowAsync();
        }

        [Fact]
        public async Task StartAsync_RunsWorkersAndStopsGracefullyOnCancellation()
        {
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration>()));
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(150);

            var run = sut.StartAsync(cts.Token);
            var completed = await Task.WhenAny(run, Task.Delay(5000));

            completed.Should().BeSameAs(run);
            run.IsCompletedSuccessfully.Should().BeTrue();
        }

        [Fact]
        public async Task StartAsync_WithDueTask_DequeuesAndProcessesIt()
        {
            // A due task is dequeued by a worker and handed to the incident service. It is then due again one
            // deadline later (not now): the checker runs in Monitor.Worker and the ping that ends the outage reaches
            // the Api, which cannot requeue it here.
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration> { Heartbeat("due") }));
            using var cts = new CancellationTokenSource();
            var run = await StartLoadedAsync(sut, cts.Token, "due");

            ForceDue("due");
            // Workers poll every 100ms: wait for the task to be processed rather than for a fixed time.
            var processed = await WaitUntilAsync(() => _queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow, TimeSpan.FromSeconds(10));
            await StopAsync(cts, run);

            processed.Should().BeTrue();
            _incidents.Created.Should().ContainSingle(c => c.ItemId == "due");
            _queue.GetAll().Should().ContainSingle(t => t.Config.ItemId == "due")
                .Which.NextExecutionTime.Should().BeAfter(DateTime.UtcNow.AddSeconds(60), "the next check is one interval plus grace away");
        }

        [Fact]
        public async Task DueTask_WithoutAPing_RaisesTheIncident_AndKeepsCheckingAfterwards()
        {
            // The outage's end (a ping) reaches another process; only the shared store tells this one. So after
            // "No ping received" the monitor stays queued and is checked again, never dropped.
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration> { Heartbeat("silent", interval: 1, grace: 0) }));
            using var cts = new CancellationTokenSource();
            var run = await StartLoadedAsync(sut, cts.Token, "silent");

            ForceDue("silent");
            var requeued = await WaitUntilAsync(() => !_incidents.Created.IsEmpty && _queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow, TimeSpan.FromSeconds(10));
            // Another process takes the ping; the next check finds it and moves the deadline to the ping's.
            await _heartbeats.RecordPingAsync("silent", DateTimeOffset.UtcNow);
            ForceDue("silent");
            var movedByPing = await WaitUntilAsync(() => _queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow, TimeSpan.FromSeconds(5));
            await StopAsync(cts, run);

            requeued.Should().BeTrue("the monitor stays queued after its incident");
            _incidents.Created.Should().ContainSingle("the first check raised the incident, the second found the ping")
                .Which.ItemId.Should().Be("silent");
            movedByPing.Should().BeTrue("the next check reads the shared store");
            _queue.GetAll().Should().ContainSingle(t => t.Config.ItemId == "silent");
        }

        [Fact]
        public async Task An_updated_interval_is_used_on_the_next_check()
        {
            var configs = new List<MonitorConfiguration> { Heartbeat("edited", interval: 60, grace: 10) };
            var sut = Build(MongoMocks.Collection(configs));
            using var cts = new CancellationTokenSource();
            var run = await StartLoadedAsync(sut, cts.Token, "edited");

            configs[0] = Heartbeat("edited", interval: 600, grace: 30);
            await sut.LoadMonitorsFromDatabaseAsync();
            var rescheduled = _queue.GetAll().Single(t => t.Config.ItemId == "edited").NextExecutionTime;

            await _heartbeats.RecordPingAsync("edited", DateTimeOffset.UtcNow.AddSeconds(-100));
            ForceDue("edited");
            var checkedAgain = await WaitUntilAsync(() => _queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow, TimeSpan.FromSeconds(5));
            await StopAsync(cts, run);

            rescheduled.Should().BeAfter(DateTime.UtcNow.AddSeconds(600), "the reload reschedules with the new interval and grace");
            checkedAgain.Should().BeTrue();
            // A ping 100 s ago is within the new 630 s deadline (the old 70 s would have raised "No ping").
            _incidents.Created.Should().BeEmpty();
            _queue.GetAll().Single(t => t.Config.ItemId == "edited").Config.IntervalInSeconds.Should().Be(600);
        }

        [Fact]
        public async Task Updated_recipients_reach_the_incident()
        {
            var configs = new List<MonitorConfiguration> { Heartbeat("people", 60, 10, "old@x.test") };
            var sut = Build(MongoMocks.Collection(configs));
            using var cts = new CancellationTokenSource();
            var run = await StartLoadedAsync(sut, cts.Token, "people");

            configs[0] = Heartbeat("people", 60, 10, "new@x.test");
            await sut.LoadMonitorsFromDatabaseAsync();
            ForceDue("people");
            await WaitUntilAsync(() => !_incidents.Created.IsEmpty, TimeSpan.FromSeconds(5));
            await StopAsync(cts, run);

            _incidents.Created.Should().ContainSingle().Which.Emails.Should().Equal("new@x.test");
        }

        [Fact]
        public async Task A_config_deactivated_during_its_check_is_dropped()
        {
            var configs = new List<MonitorConfiguration> { Heartbeat("gone") };
            var store = new GatedHeartbeatStore();
            var sut = Build(MongoMocks.Collection(configs), store: store);
            using var cts = new CancellationTokenSource();
            var run = await StartLoadedAsync(sut, cts.Token, "gone");

            ForceDue("gone");
            (await WaitUntilAsync(() => store.Waiting, TimeSpan.FromSeconds(5))).Should().BeTrue("the check is reading the store");
            configs.Clear();
            await sut.LoadMonitorsFromDatabaseAsync();
            store.Release();
            await Task.Delay(500);
            await StopAsync(cts, run);

            _incidents.Created.Should().BeEmpty("a disabled monitor raises nothing");
            _queue.GetAll().Should().BeEmpty("and is not put back");
        }

        [Fact]
        public async Task A_check_cancelled_while_reading_the_store_raises_nothing()
        {
            var store = new GatedHeartbeatStore();
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration> { Heartbeat("late") }), store: store);
            using var cts = new CancellationTokenSource();
            var run = await StartLoadedAsync(sut, cts.Token, "late");

            ForceDue("late");
            (await WaitUntilAsync(() => store.Waiting, TimeSpan.FromSeconds(5))).Should().BeTrue();
            await cts.CancelAsync(); // the lease is lost while the store answers
            store.Release();
            await Task.WhenAny(run, Task.Delay(5000));

            _incidents.Created.Should().BeEmpty("a check finishing after the term ended must not alert");
        }

        [Fact]
        public async Task A_zero_deadline_does_not_spin()
        {
            var store = new CountingHeartbeatStore();
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration> { Heartbeat("zero", interval: 0, grace: 0) }), store: store);
            using var cts = new CancellationTokenSource();

            var run = sut.StartAsync(cts.Token);
            await Task.Delay(1500);
            await StopAsync(cts, run);

            _incidents.Created.Should().HaveCount(1, "after the incident the next check waits at least 30 s");
            store.Reads.Should().BeLessThanOrEqualTo(2);
            _queue.GetAll().Single().NextExecutionTime.Should().BeAfter(DateTime.UtcNow.AddSeconds(25));
        }

        [Fact]
        public async Task An_item_is_not_queued_again_until_its_incident_is_created()
        {
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration> { Heartbeat("slow") }));
            _incidents.Delay = TimeSpan.FromMilliseconds(600);
            using var cts = new CancellationTokenSource();
            var run = await StartLoadedAsync(sut, cts.Token, "slow");

            ForceDue("slow");
            (await WaitUntilAsync(() => !_incidents.Created.IsEmpty, TimeSpan.FromSeconds(5))).Should().BeTrue();
            var queuedDuringCreate = _queue.GetAll().Any(t => t.Config.ItemId == "slow");
            (await WaitUntilAsync(() => _queue.GetAll().Any(t => t.Config.ItemId == "slow"), TimeSpan.FromSeconds(5))).Should().BeTrue();
            await StopAsync(cts, run);

            queuedDuringCreate.Should().BeFalse("one item is never checked twice at once");
            _incidents.MaxInFlight.Should().Be(1);
        }

        [Fact]
        public async Task Concurrent_reloads_queue_each_monitor_once()
        {
            var configs = Enumerable.Range(0, 300).Select(i => Heartbeat("m" + i)).ToList();
            var coll = MongoMocks.Collection(configs);
            coll.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<MonitorConfiguration>>(),
                    It.IsAny<FindOptions<MonitorConfiguration, MonitorConfiguration>>(), It.IsAny<CancellationToken>()))
                .Returns(async () => { await Task.Delay(50); return MongoMocks.Cursor(configs).Object; });
            var sut = Build(coll);

            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => sut.LoadMonitorsFromDatabaseAsync())));

            _queue.GetAll().Should().HaveCount(300);
            _queue.GetAll().Select(t => t.Config.ItemId).Should().OnlyHaveUniqueItems();
        }

        [Fact]
        public async Task A_new_term_starts_from_the_database_not_from_the_last_terms_queue()
        {
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration> { Heartbeat("live") }));
            // Left over from an earlier term: a monitor deleted while this replica was not leader, and a stale schedule.
            _queue.Enqueue(new HealthQueueTask(Heartbeat("ghost")) { NextExecutionTime = DateTime.UtcNow.AddSeconds(-60) });
            using var cts = new CancellationTokenSource();

            var run = await StartLoadedAsync(sut, cts.Token, "live");
            await Task.Delay(300);
            await StopAsync(cts, run);

            _queue.GetAll().Select(t => t.Config.ItemId).Should().Equal("live");
            _incidents.Created.Should().BeEmpty("no burst of checks from the old schedule");
        }

        private sealed class GatedHeartbeatStore : IHeartbeatStore
        {
            private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public volatile bool Waiting;

            public void Release() => _gate.TrySetResult();

            public Task RecordPingAsync(string itemId, DateTimeOffset at) => Task.CompletedTask;

            public async Task<DateTimeOffset?> GetLastPingAsync(string itemId)
            {
                Waiting = true;
                await _gate.Task;
                return null;
            }
        }

        private sealed class CountingHeartbeatStore : IHeartbeatStore
        {
            public int Reads;

            public Task RecordPingAsync(string itemId, DateTimeOffset at) => Task.CompletedTask;

            public Task<DateTimeOffset?> GetLastPingAsync(string itemId)
            {
                Interlocked.Increment(ref Reads);
                return Task.FromResult<DateTimeOffset?>(null);
            }
        }

        private sealed class ThrowingHeartbeatStore : IHeartbeatStore
        {
            public Task RecordPingAsync(string itemId, DateTimeOffset at) => throw new InvalidOperationException("redis down");

            public Task<DateTimeOffset?> GetLastPingAsync(string itemId) => Task.FromResult<DateTimeOffset?>(null);
        }

        [Fact]
        public async Task HandlePingEvent_WhenTheStoreThrows_StillAcceptsThePing_AndRequeuesLocally()
        {
            var config = new MonitorConfiguration
            {
                ItemId = "a", IsActive = true, IntervalInSeconds = 60, GracePeriodInSeconds = 10,
                MonitorConfigurationType = MonitorConfigurationTypes.InboundPing
            };
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration> { config }), store: new ThrowingHeartbeatStore());
            await sut.LoadMonitorsFromDatabaseAsync();
            var before = _queue.GetAll().Single(t => t.Config.ItemId == "a").NextExecutionTime;
            await Task.Delay(20);

            var act = async () => await sut.HandlePingEventAsync("a");

            await act.Should().NotThrowAsync();
            _queue.GetAll().Single(t => t.Config.ItemId == "a").NextExecutionTime.Should().BeAfter(before);
        }

        [Fact]
        public async Task HandlePingEvent_RecordsThePingInTheSharedStore()
        {
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration>()));
            var before = DateTimeOffset.UtcNow;

            await sut.HandlePingEventAsync("a");

            var last = await _heartbeats.GetLastPingAsync("a");
            last.Should().NotBeNull();
            last!.Value.Should().BeOnOrAfter(before);
        }

        [Fact]
        public async Task DueTask_WithAPingRecordedByAnotherProcess_RaisesNoIncident_AndIsRequeued()
        {
            // The ping hit another replica: this process has no local requeue, only the shared store knows.
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration> { Heartbeat("pinged") }));
            using var cts = new CancellationTokenSource();
            var run = await StartLoadedAsync(sut, cts.Token, "pinged");
            var pingedAt = DateTimeOffset.UtcNow;
            await _heartbeats.RecordPingAsync("pinged", pingedAt);

            ForceDue("pinged");
            var requeued = await WaitUntilAsync(() => _queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow, TimeSpan.FromSeconds(10));
            await StopAsync(cts, run);

            requeued.Should().BeTrue("a recent shared ping moves the deadline instead of raising 'No ping received'");
            _incidents.Created.Should().BeEmpty();
            _queue.GetAll().Should().ContainSingle(t => t.Config.ItemId == "pinged")
                .Which.NextExecutionTime.Should().BeCloseTo(pingedAt.UtcDateTime.AddSeconds(70), TimeSpan.FromSeconds(1));
        }

        private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return true;

                await Task.Delay(25);
            }

            return condition();
        }

        [Fact]
        public async Task HandlePingEventAsync_WhenIncidentHandlingThrows_SwallowsInBackground()
        {
            // The incident lookup throws; the error must be caught inside the fire-and-forget task and
            // never surface to the caller.
            var db = new MongoMocks.DbBuilder()
                .With(MongoMocks.Collection(new List<MonitorConfiguration>()))
                .With(MongoMocks.CollectionThrowing<MonitorIncident>())
                .With(new List<ProjectPeople>())
                .With(new List<EmailTemplate>())
                .With(new List<MailServerConfiguration>());
            var secret = MongoMocks.BlocksSecret().Object;
            var healthRepo = new HealthConfigurationRepoService(new Mock<ILogger<HealthConfigurationRepoService>>().Object, db.Provider, secret, PassThroughMonitorDataAccess.Instance);
            var alertRepo = new AlertRepoService(db.Provider, secret);
            var email = new EmailAlertService(new Mock<ILogger<EmailAlertService>>().Object, alertRepo, AlertMailTestDoubles.PasswordResolver());
            var notification = new NotificationAlertService(new Mock<ILogger<NotificationAlertService>>().Object, new Mock<IHttpHelperServices>().Object,
                new Mock<ICryptoService>().Object, new Mock<ITenants>().Object, alertRepo, new Mock<IConfiguration>().Object);
            var incidentService = new HealthIncidentService(new Mock<ILogger<HealthIncidentService>>().Object, db.Provider, healthRepo, email, notification, secret, PassThroughMonitorDataAccess.Instance);
            var sut = new HealthCheckService(new HealthQueueManager(), new Mock<ILogger<HealthCheckService>>().Object, healthRepo, incidentService, _heartbeats, workerCount: 1);

            var act = async () =>
            {
                await sut.HandlePingEventAsync("m1");
                await Task.Delay(200);
            };

            await act.Should().NotThrowAsync();
        }
            // ---------- Reload and term start never lose a monitor (M1) ----------

        /// <summary>
        /// A monitor that is active but not queued (the state an interleaved reload and term start could leave) is put
        /// back by the next reload, even when its interval did not change.
        /// </summary>
        [Fact]
        public async Task Reload_queues_an_active_monitor_that_is_missing_from_the_queue()
        {
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration> { Heartbeat("a") }));
            await sut.LoadMonitorsFromDatabaseAsync();
            lock (_queue) { _queue.Clear(); }

            await sut.LoadMonitorsFromDatabaseAsync();

            _queue.GetAll().Select(t => t.Config.ItemId).Should().Equal("a");
        }

        /// <summary>
        /// A term start clears the cache and the queue under the load gate: while a reload is between its database read
        /// and its queue writes, the start waits, so the reload cannot re-add a monitor to the cache after the clear and
        /// leave it unqueued.
        /// </summary>
        [Fact]
        public async Task Term_start_waits_for_a_reload_in_progress_before_clearing()
        {
            var access = new GatedConfigurationReads();
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration> { Heartbeat("a") }), access: access);
            await sut.LoadMonitorsFromDatabaseAsync();

            access.Arm();
            var reload = sut.LoadMonitorsFromDatabaseAsync();
            await access.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            using var cts = new CancellationTokenSource();
            var run = sut.StartAsync(cts.Token);
            await Task.Delay(200);
            _queue.GetAll().Select(t => t.Config.ItemId).Should().Equal(["a"], "the start must not clear while the reload holds the gate");

            access.Release();
            await reload.WaitAsync(TimeSpan.FromSeconds(5));
            (await WaitUntilAsync(() => _queue.GetAll().Any(t => t.Config.ItemId == "a"), TimeSpan.FromSeconds(5)))
                .Should().BeTrue("the new term loads the monitor");
            await StopAsync(cts, run);
            _queue.GetAll().Count(t => t.Config.ItemId == "a").Should().BeLessThanOrEqualTo(1);
        }

        /// <summary>Monitor configuration reads that block, once armed, until released.</summary>
        private sealed class GatedConfigurationReads : global::Monitor.DomainService.Shared.DataAccess.IMonitorDataAccess
        {
            private readonly PassThroughMonitorDataAccess _inner = PassThroughMonitorDataAccess.Instance;
            private TaskCompletionSource _gate = CompletedGate();
            public TaskCompletionSource Entered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            private static TaskCompletionSource CompletedGate()
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                done.SetResult();
                return done;
            }

            public void Arm()
            {
                Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            public void Release() => _gate.TrySetResult();

            public async Task<global::Monitor.DomainService.Shared.DataAccess.ReadScope<T>> ReadAsync<T>(string schema, FilterDefinition<T> filter, string callSite, string tenantId = null, bool useProjection = true)
            {
                if (schema == global::Monitor.DomainService.Shared.DataAccess.MonitorSchemas.MonitorConfiguration)
                {
                    var gate = _gate;
                    Entered.TrySetResult();
                    await gate.Task;
                }

                return await _inner.ReadAsync(schema, filter, callSite, tenantId, useProjection);
            }

            public Task<FilterDefinition<T>> EditFilterAsync<T>(string schema, FilterDefinition<T> filter, string callSite, string tenantId = null) => _inner.EditFilterAsync(schema, filter, callSite, tenantId);
            public Task<FilterDefinition<T>> DeleteFilterAsync<T>(string schema, FilterDefinition<T> filter, string callSite, string tenantId = null) => _inner.DeleteFilterAsync(schema, filter, callSite, tenantId);
            public Task<bool> InsertAllowedAsync(string schema, string callSite, string tenantId = null) => _inner.InsertAllowedAsync(schema, callSite, tenantId);
            public Task<T> PrepareWriteAsync<T>(string schema, T entity, bool isInsert, string callSite, string tenantId = null) => _inner.PrepareWriteAsync(schema, entity, isInsert, callSite, tenantId);
            public Task<T> PrepareUpsertAsync<T>(string schema, T entity, IMongoCollection<T> collection, FilterDefinition<T> filter, string callSite, string tenantId = null) => _inner.PrepareUpsertAsync(schema, entity, collection, filter, callSite, tenantId);
            public Task<T> PrepareReplaceAsync<T>(string schema, T entity, IMongoCollection<T> collection, FilterDefinition<T> filter, string callSite, string tenantId = null) => _inner.PrepareReplaceAsync(schema, entity, collection, filter, callSite, tenantId);
            public Task CheckUpdateAsync<T>(string schema, UpdateDefinition<T> update, string callSite, string tenantId = null) => _inner.CheckUpdateAsync(schema, update, callSite, tenantId);
        }
    }
}
