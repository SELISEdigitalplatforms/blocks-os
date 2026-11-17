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

        private HealthCheckService Build(Mock<IMongoCollection<MonitorConfiguration>> configColl, IEnumerable<MonitorIncident> incidents = null, IHeartbeatStore store = null)
        {
            var db = new MongoMocks.DbBuilder()
                .With(configColl)
                .With(incidents ?? new List<MonitorIncident>())
                .With(new List<ProjectPeople>())
                .With(new List<EmailTemplate>())
                .With(new List<MailServerConfiguration>());
            var secret = MongoMocks.BlocksSecret().Object;

            var healthRepo = new HealthConfigurationRepoService(new Mock<ILogger<HealthConfigurationRepoService>>().Object, db.Provider, secret, PassThroughMonitorDataAccess.Instance);
            var alertRepo = new AlertRepoService(db.Provider, secret);
            var email = new EmailAlertService(new Mock<ILogger<EmailAlertService>>().Object, alertRepo, AlertMailTestDoubles.PasswordResolver());
            var http = new Mock<IHttpHelperServices>();
            http.Setup(h => h.MakeHttpRequest<NotificationResponse>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<HttpMethod>(),
                    It.IsAny<object>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<string>()))
                .ReturnsAsync((new NotificationResponse { IsSuccess = true }, new HttpResponseMessage(HttpStatusCode.OK)));
            var notification = new NotificationAlertService(new Mock<ILogger<NotificationAlertService>>().Object, http.Object,
                new Mock<ICryptoService>().Object, new Mock<ITenants>().Object, alertRepo, new Mock<IConfiguration>().Object);
            var incidentService = new HealthIncidentService(new Mock<ILogger<HealthIncidentService>>().Object, db.Provider, healthRepo, email, notification, secret, PassThroughMonitorDataAccess.Instance);

            return new HealthCheckService(_queue, new Mock<ILogger<HealthCheckService>>().Object, healthRepo, incidentService, store ?? _heartbeats, workerCount: 1);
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
            // A task whose scheduled time is already in the past must be dequeued by a worker and handed
            // to the incident service. It is then due again one deadline later (not now): the checker runs in
            // Monitor.Worker and the ping that ends the outage reaches the Api, which cannot requeue it here.
            var config = new MonitorConfiguration
            {
                ItemId = "due", Url = "http://due", IntervalInSeconds = 60, GracePeriodInSeconds = 10,
                MonitorConfigurationType = MonitorConfigurationTypes.InboundPing
            };
            _queue.Enqueue(new HealthQueueTask(config) { NextExecutionTime = System.DateTime.UtcNow.AddSeconds(-5) });
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration>()));
            using var cts = new CancellationTokenSource();

            var run = sut.StartAsync(cts.Token);

            // Workers poll every 100ms, so wait for the task to be processed instead of cancelling after a
            // fixed delay: on a loaded CI agent the worker can be scheduled late and never see the task.
            var processed = await WaitUntilAsync(() => _queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow, TimeSpan.FromSeconds(10));

            cts.Cancel();
            await Task.WhenAny(run, Task.Delay(5000));

            processed.Should().BeTrue();
            _queue.GetAll().Should().ContainSingle(t => t.Config.ItemId == "due")
                .Which.NextExecutionTime.Should().BeAfter(DateTime.UtcNow.AddSeconds(60), "the next check is one interval plus grace away");
        }

        [Fact]
        public async Task DueTask_WithoutAPing_RaisesTheIncident_AndKeepsCheckingAfterwards()
        {
            // The outage's end (a ping) reaches another process; only the shared store tells this one. So after
            // "No ping received" the monitor stays queued and is checked again, never dropped.
            var config = new MonitorConfiguration
            {
                ItemId = "silent", Url = "http://silent", Name = "silent", IntervalInSeconds = 1, GracePeriodInSeconds = 0,
                MonitorConfigurationType = MonitorConfigurationTypes.InboundPing
            };
            var incidents = new List<MonitorIncident>();
            _queue.Enqueue(new HealthQueueTask(config) { NextExecutionTime = DateTime.UtcNow.AddSeconds(-5) });
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration>()), incidents);
            using var cts = new CancellationTokenSource();

            var run = sut.StartAsync(cts.Token);
            var requeued = await WaitUntilAsync(() => _queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow, TimeSpan.FromSeconds(10));
            // Another process takes the ping; the next check (one second later) finds it and moves the deadline.
            await _heartbeats.RecordPingAsync("silent", DateTimeOffset.UtcNow);
            var movedByPing = await WaitUntilAsync(() => _queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow.AddMilliseconds(500), TimeSpan.FromSeconds(5));
            cts.Cancel();
            await Task.WhenAny(run, Task.Delay(5000));

            requeued.Should().BeTrue("the monitor stays queued after its incident");
            movedByPing.Should().BeTrue("the next check reads the shared store");
            _queue.GetAll().Should().ContainSingle(t => t.Config.ItemId == "silent");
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
            var config = new MonitorConfiguration
            {
                ItemId = "pinged", Url = "http://pinged", IntervalInSeconds = 60, GracePeriodInSeconds = 10,
                MonitorConfigurationType = MonitorConfigurationTypes.InboundPing
            };
            await _heartbeats.RecordPingAsync("pinged", DateTimeOffset.UtcNow);
            _queue.Enqueue(new HealthQueueTask(config) { NextExecutionTime = DateTime.UtcNow.AddSeconds(-5) });
            var sut = Build(MongoMocks.Collection(new List<MonitorConfiguration>()));
            using var cts = new CancellationTokenSource();

            var run = sut.StartAsync(cts.Token);
            var requeued = await WaitUntilAsync(() => _queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow, TimeSpan.FromSeconds(10));
            cts.Cancel();
            await Task.WhenAny(run, Task.Delay(5000));

            requeued.Should().BeTrue("a recent shared ping moves the deadline instead of raising 'No ping received'");
            _queue.GetAll().Should().ContainSingle(t => t.Config.ItemId == "pinged");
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
    }

    public class HealthCheckBackgroundWorkerTests
    {
        [Fact]
        public async Task ExecuteAsync_InvokesHealthCheckServiceStart()
        {
            var queue = new HealthQueueManager();
            var db = new MongoMocks.DbBuilder()
                .With(new List<MonitorConfiguration>()).With(new List<MonitorIncident>())
                .With(new List<ProjectPeople>()).With(new List<EmailTemplate>()).With(new List<MailServerConfiguration>());
            var secret = MongoMocks.BlocksSecret().Object;
            var healthRepo = new HealthConfigurationRepoService(new Mock<ILogger<HealthConfigurationRepoService>>().Object, db.Provider, secret, PassThroughMonitorDataAccess.Instance);
            var alertRepo = new AlertRepoService(db.Provider, secret);
            var email = new EmailAlertService(new Mock<ILogger<EmailAlertService>>().Object, alertRepo, AlertMailTestDoubles.PasswordResolver());
            var notification = new NotificationAlertService(new Mock<ILogger<NotificationAlertService>>().Object,
                new Mock<IHttpHelperServices>().Object, new Mock<ICryptoService>().Object, new Mock<ITenants>().Object, alertRepo, new Mock<IConfiguration>().Object);
            var incidentService = new HealthIncidentService(new Mock<ILogger<HealthIncidentService>>().Object, db.Provider, healthRepo, email, notification, secret, PassThroughMonitorDataAccess.Instance);

            // StartAsync is virtual, so mock it to observe the worker delegating to it.
            var healthCheck = new Mock<HealthCheckService>(queue, new Mock<ILogger<HealthCheckService>>().Object, healthRepo, incidentService, new InMemoryHeartbeatStore(), 1) { CallBase = false };
            var started = new TaskCompletionSource();
            healthCheck.Setup(s => s.StartAsync(It.IsAny<CancellationToken>()))
                .Callback(() => started.TrySetResult())
                .Returns(Task.CompletedTask);

            var worker = new HealthCheckBackgroundWorker(healthCheck.Object, new Mock<ILogger<HealthCheckBackgroundWorker>>().Object);

            await worker.StartAsync(CancellationToken.None);
            await Task.WhenAny(started.Task, Task.Delay(2000));
            await worker.StopAsync(CancellationToken.None);

            healthCheck.Verify(s => s.StartAsync(It.IsAny<CancellationToken>()), Times.Once);
        }
    }
}
