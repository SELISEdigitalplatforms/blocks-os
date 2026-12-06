using System.Text.Json;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Events;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>Monitor intake of the service events on a real Mongo: batch dedupe, size limit, minute rows of several pods, pod event upsert, the build report read on demand.</summary>
    public sealed class FunctionAppMonitorTests : IClassFixture<MongoIntegrationFixture>
    {
        private const string PodA = "pod-a";
        private readonly MongoIntegrationFixture _mongo;
        private readonly FunctionAppMonitorIntakeService _intake;
        private readonly FunctionAppMonitorQueryService _query;
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IFunctionsServiceClient> _service = new();
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..10];
        private readonly DateTime _minute = new(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, DateTime.UtcNow.Hour, DateTime.UtcNow.Minute, 0, DateTimeKind.Utc);

        public FunctionAppMonitorTests(MongoIntegrationFixture mongo)
        {
            _mongo = mongo;
            _intake = new FunctionAppMonitorIntakeService(new FunctionAppMonitorRepository(mongo.DbContextProvider), _tenants.Object, NullLogger<FunctionAppMonitorIntakeService>.Instance);
            _query = new FunctionAppMonitorQueryService(new FunctionAppMonitorQueryRepository(mongo.DbContextProvider), _service.Object, NullLogger<FunctionAppMonitorQueryService>.Instance);
            _tenants.Setup(t => t.GetAsync(_tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppTenantEntity { TenantId = _tenant });
        }

        private FunctionTenantMinutes Batch(string pod, string? batchId = null, int rows = 1, string? tenant = null) => new()
        {
            BatchId = batchId ?? Guid.NewGuid().ToString(),
            TenantId = tenant ?? _tenant,
            PodName = pod,
            Minutes =
            [
                .. Enumerable.Range(0, rows).Select(i => new MinuteSummary
                {
                    Minute = _minute, FunctionId = i == 0 ? "orders" : "orders" + i, PodName = pod, Count = 10, Errors = 1, DurationMsSum = 100, DurationMsMax = 40,
                    Histogram = [0, 0, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
                }),
            ],
        };

        [Fact]
        public async Task ReplayedBatch_IsStoredOnce()
        {
            var batch = Batch(PodA);

            await _intake.StoreTenantMinutesAsync(batch);
            await _intake.StoreTenantMinutesAsync(batch);

            (await Stats()).Single().Count.Should().Be(10);
        }

        [Fact]
        public async Task MinuteRowsOfSeveralPods_AddUp()
        {
            await _intake.StoreTenantMinutesAsync(Batch(PodA));
            await _intake.StoreTenantMinutesAsync(Batch("pod-b"));

            var point = (await Stats()).Single();
            point.Count.Should().Be(20);
            point.Errors.Should().Be(2);
            point.P95Ms.Should().Be(25);
        }

        [Fact]
        public async Task MinutesOfAnUnknownTenant_AreDropped_AndNothingIsClaimedOrWritten()
        {
            var repository = new Mock<IFunctionAppMonitorRepository>();
            var intake = new FunctionAppMonitorIntakeService(repository.Object, _tenants.Object, NullLogger<FunctionAppMonitorIntakeService>.Instance);

            await intake.StoreTenantMinutesAsync(Batch(PodA, tenant: "UNKNOWN"));

            repository.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task MinutesWithAnInvalidTenantId_AreRefused()
        {
            var act = () => _intake.StoreTenantMinutesAsync(Batch(PodA, tenant: "a:b"));

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public async Task HugeBatch_IsRefusedWith413()
        {
            var act = () => _intake.StoreTenantMinutesAsync(Batch(PodA, rows: MonitorLimits.MaxBatchItems + 1));

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(413);
        }

        [Fact]
        public async Task SplitBatchParts_AreStoredEach_AndDedupedByTheirFullId()
        {
            var id = Guid.NewGuid().ToString();

            await _intake.StoreTenantMinutesAsync(Batch(PodA, batchId: id + ":1"));
            await _intake.StoreTenantMinutesAsync(Batch(PodA, batchId: id + ":2"));
            await _intake.StoreTenantMinutesAsync(Batch(PodA, batchId: id + ":2"));

            (await Stats()).Single().Count.Should().Be(20);
        }

        [Fact]
        public async Task BatchWithoutAUuid_IsRefused()
        {
            var act = () => _intake.StoreTenantMinutesAsync(Batch(PodA, batchId: "not-a-uuid"));

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public async Task PodEvents_AreUpsertedByEventId_AndOtherTenantsAreDropped()
        {
            FunctionServiceMonitor Service(long count) => new()
            {
                BatchId = Guid.NewGuid().ToString(),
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

        [Fact]
        public async Task Build_ReadsItsReportFromTheService_WhenAsked_AndOsStoresNone()
        {
            await _mongo.DbContextProvider.GetCollection<FunctionAppBuildEntity>(_tenant, "FunctionAppBuilds")
                .InsertOneAsync(new FunctionAppBuildEntity { Id = "b1", TenantId = _tenant, DeployId = "d1", Status = "failed", ErrorCount = 1, ReceivedAt = DateTime.UtcNow });
            _service.Setup(s => s.SendAsync(HttpMethod.Get, "/v1/deploys/d1", null, "u1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(JsonDocument.Parse("""{"deployId":"d1","report":{"status":"failed","errors":[{"code":"FN_X"}]}}""").RootElement);

            var build = await _query.GetBuildAsync(_tenant, "u1", "b1");

            build.ReportJson.Should().Contain("FN_X");
            (await _query.GetBuildsAsync(_tenant, 0, 20)).Items.Single(b => b.Id == "b1").ReportJson.Should().BeNull("the list never reads reports and nothing was stored");
        }

        [Fact]
        public async Task Build_WhenTheServiceCannotAnswer_IsStillShown_WithoutAReport()
        {
            await _mongo.DbContextProvider.GetCollection<FunctionAppBuildEntity>(_tenant, "FunctionAppBuilds")
                .InsertOneAsync(new FunctionAppBuildEntity { Id = "b2", TenantId = _tenant, DeployId = "d2", Status = "failed", ReceivedAt = DateTime.UtcNow });
            _service.Setup(s => s.SendAsync(HttpMethod.Get, "/v1/deploys/d2", null, null, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new FunctionAppException(503, FunctionAppCodes.ServiceError, "down"));

            var build = await _query.GetBuildAsync(_tenant, null, "b2");

            build.Status.Should().Be("failed");
            build.ReportJson.Should().BeNull();
        }

        private Task<IReadOnlyList<FunctionAppMinutePoint>> Stats() => _query.GetStatsAsync(_tenant, _minute.AddMinutes(-1), _minute.AddMinutes(1), null);
    }
}
