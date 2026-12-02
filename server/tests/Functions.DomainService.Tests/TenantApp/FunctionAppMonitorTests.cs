using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>Monitor intake on a real Mongo: batch dedupe, size limit, minute rows of several pods, pod event upsert.</summary>
    public sealed class FunctionAppMonitorTests : IClassFixture<MongoIntegrationFixture>
    {
        private const string PodA = "pod-a";
        private readonly FunctionAppMonitorIntakeService _intake;
        private readonly FunctionAppMonitorQueryService _query;
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..10];
        private readonly DateTime _minute = new(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, DateTime.UtcNow.Hour, DateTime.UtcNow.Minute, 0, DateTimeKind.Utc);

        public FunctionAppMonitorTests(MongoIntegrationFixture mongo)
        {
            _intake = new FunctionAppMonitorIntakeService(new FunctionAppMonitorRepository(mongo.DbContextProvider), _tenants.Object, NullLogger<FunctionAppMonitorIntakeService>.Instance);
            _query = new FunctionAppMonitorQueryService(new FunctionAppMonitorQueryRepository(mongo.DbContextProvider));
            _tenants.Setup(t => t.GetAsync(_tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppTenantEntity { TenantId = _tenant });
        }

        private TenantMonitorBatch Batch(string pod, int runs = 1, string? batchId = null) => new()
        {
            BatchId = batchId ?? Guid.NewGuid().ToString(),
            PodName = pod,
            SentAt = DateTime.UtcNow,
            Runs = [.. Enumerable.Range(0, runs).Select(i => new RunRecord
            {
                RequestId = $"{pod}-r{i}", FunctionId = "orders", Trigger = "http", Outcome = "ok", DurationMs = 12, EndedAt = DateTime.UtcNow, PodName = pod,
            })],
            Minutes =
            [
                new MinuteSummary
                {
                    Minute = _minute, FunctionId = "orders", PodName = pod, Count = 10, Errors = 1, DurationMsSum = 100, DurationMsMax = 40,
                    Histogram = [0, 0, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
                },
            ],
        };

        [Fact]
        public async Task ReplayedBatch_IsStoredOnce()
        {
            var batch = Batch(PodA);

            await _intake.StoreTenantBatchAsync(_tenant, batch);
            await _intake.StoreTenantBatchAsync(_tenant, batch);

            (await _query.GetRunsAsync(_tenant, new FunctionAppRunQuery(), 0, 50)).TotalCount.Should().Be(1);
            (await Stats()).Single().Count.Should().Be(10);
        }

        [Fact]
        public async Task MinuteRowsOfSeveralPods_AddUp()
        {
            await _intake.StoreTenantBatchAsync(_tenant, Batch(PodA));
            await _intake.StoreTenantBatchAsync(_tenant, Batch("pod-b"));

            var point = (await Stats()).Single();
            point.Count.Should().Be(20);
            point.Errors.Should().Be(2);
            point.P95Ms.Should().Be(25);
        }

        [Fact]
        public async Task HugeBatch_IsRefusedWith413()
        {
            var act = () => _intake.StoreTenantBatchAsync(_tenant, Batch(PodA, runs: MonitorLimits.MaxBatchItems + 1));

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(413);
        }

        [Fact]
        public async Task BatchWithoutAUuid_IsRefused()
        {
            var act = () => _intake.StoreTenantBatchAsync(_tenant, Batch(PodA, batchId: "not-a-uuid"));

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public async Task PodEvents_AreUpsertedByEventId_AndOtherTenantsAreDropped()
        {
            ServiceMonitorBatch Service(long count) => new()
            {
                BatchId = Guid.NewGuid().ToString(),
                Replica = "svc-0",
                SentAt = DateTime.UtcNow,
                PodEvents =
                [
                    new PodEventRecord { EventId = "e1", TenantId = _tenant, Kind = "restart", Reason = "OOMKilled", Message = "m", Count = count, At = DateTime.UtcNow },
                    new PodEventRecord { EventId = "e2", TenantId = "UNKNOWN", Kind = "restart", Reason = "x", Message = "m", Count = 1, At = DateTime.UtcNow },
                ],
            };

            await _intake.StoreServiceBatchAsync(Service(1));
            await _intake.StoreServiceBatchAsync(Service(3));

            var events = await _query.GetPodEventsAsync(_tenant, 0, 20);
            events.Items.Should().ContainSingle(e => e.Id == "e1" && e.Count == 3);
            events.Items.Should().NotContain(e => e.Id == "e2");
        }

        private Task<IReadOnlyList<FunctionAppMinutePoint>> Stats() => _query.GetStatsAsync(_tenant, _minute.AddMinutes(-1), _minute.AddMinutes(1), null);

        [Fact]
        public async Task Runs_FilterByOutcomeTriggerAndTime()
        {
            var batch = new TenantMonitorBatch
            {
                BatchId = Guid.NewGuid().ToString(), PodName = PodA, SentAt = DateTime.UtcNow,
                Runs =
                [
                    new RunRecord { RequestId = "ok", FunctionId = "orders", Trigger = "http", Outcome = "ok", DurationMs = 1, EndedAt = DateTime.UtcNow, PodName = PodA },
                    new RunRecord { RequestId = "err", FunctionId = "orders", Trigger = "schedule", Outcome = "error", DurationMs = 1, EndedAt = DateTime.UtcNow, PodName = PodA },
                ],
            };
            await _intake.StoreTenantBatchAsync(_tenant, batch);

            (await _query.GetRunsAsync(_tenant, new FunctionAppRunQuery(Outcome: "error"), 0, 50)).Items.Should().ContainSingle(r => r.RequestId == "err");
            (await _query.GetRunsAsync(_tenant, new FunctionAppRunQuery(Trigger: "http"), 0, 50)).Items.Should().ContainSingle(r => r.Trigger == "http");
            (await _query.GetRunsAsync(_tenant, new FunctionAppRunQuery(From: DateTime.UtcNow.AddHours(1)), 0, 50)).TotalCount.Should().Be(0);
        }

        [Fact]
        public async Task Logs_FilterByFunctionAndLevel_NewestFirst()
        {
            var batch = new TenantMonitorBatch
            {
                BatchId = Guid.NewGuid().ToString(), PodName = PodA, SentAt = DateTime.UtcNow,
                Logs =
            [
                new RunLogRecord { RequestId = "r1", FunctionId = "orders", Level = "info", Message = "old", At = DateTime.UtcNow.AddSeconds(-5), Seq = 1 },
                new RunLogRecord { RequestId = "r1", FunctionId = "orders", Level = "error", Message = "new", At = DateTime.UtcNow, Seq = 2 },
                new RunLogRecord { RequestId = "r2", FunctionId = "billing", Level = "error", Message = "other", At = DateTime.UtcNow, Seq = 1 },
            ],
            };
            await _intake.StoreTenantBatchAsync(_tenant, batch);

            var orders = await _query.GetLogsAsync(_tenant, new FunctionAppLogQuery(FunctionId: "orders"), 0, 50);
            var errors = await _query.GetLogsAsync(_tenant, new FunctionAppLogQuery(Level: "error"), 0, 50);

            orders.Items.Select(l => l.Message).Should().Equal("new", "old");
            errors.TotalCount.Should().Be(2);
        }

        [Theory]
        [InlineData("maybe", null)]
        [InlineData(null, "cron")]
        public async Task Runs_UnknownOutcomeOrTrigger_Answers400(string? outcome, string? trigger)
        {
            var act = () => _query.GetRunsAsync(_tenant, new FunctionAppRunQuery(Outcome: outcome, Trigger: trigger), 0, 20);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }
    }
}
