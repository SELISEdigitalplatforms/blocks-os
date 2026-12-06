using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Access;
using Functions.DomainService.TenantApp.Events;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The service's deploy result on the bus (FunctionDeployFinished): who it may change, what it stores, the lockfile fetch and its checks.</summary>
    public sealed class DeployFinishedServiceTests
    {
        private const string Tenant = "TENANTA";
        private const string DeployId = "d1";
        private const string Lockfile = """{"lockfileVersion":3,"packages":{}}""";
        private static readonly string LockfileHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Lockfile)));

        private readonly Mock<IFunctionAppDeployRepository> _deploys = new();
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IFunctionAppMonitorRepository> _monitor = new();
        private readonly Mock<IFunctionAppLockfileRepository> _lockfiles = new();
        private readonly Mock<IFunctionAppAuditWriter> _audit = new();
        private readonly Mock<IFunctionsServiceClient> _service = new();
        private readonly Mock<IPendingLockfileRepository> _pending = new();
        private readonly Mock<IFunctionPermissionService> _permissions = new();
        private readonly List<TimeSpan> _pauses = [];

        private DeployFinishedService Service() => new(_deploys.Object, _tenants.Object,
            new DeployFinishedParts(_monitor.Object, new DeployLockfileService(_lockfiles.Object, _service.Object) { Pause = (_, _) => Task.CompletedTask }, _pending.Object, _audit.Object, _permissions.Object),
            NullLogger<DeployFinishedService>.Instance)
        {
            Pause = (time, _) => { _pauses.Add(time); return Task.CompletedTask; },
        };

        private void PendingSavedFor(string sha) => _pending.Verify(p => p.SetAsync(It.Is<FunctionAppPendingLockfileEntity>(e => e.TenantId == Tenant && e.DeployId == DeployId && e.Sha256 == sha && e.BuildId == "b1"), It.IsAny<CancellationToken>()), Times.Once);

        private void Record(string kind = "deploy")
            => _deploys.Setup(d => d.GetAsync(DeployId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FunctionAppDeployEntity { DeployId = DeployId, TenantId = Tenant, Kind = kind, CommitId = "c9", BuildId = "b1" });

        private static FunctionDeployFinished Message(string status = "succeeded", string? lockfileSha256 = null, string tenantId = Tenant) => new()
        {
            DeployId = DeployId,
            TenantId = tenantId,
            Kind = "deploy",
            Status = status,
            Stage = "done",
            Build = new FunctionDeployBuild { BuildId = "b1", Status = status, Stage = "done", Hash = "h", ErrorCount = 2, WarningCount = 1 },
            LockfileSha256 = lockfileSha256,
        };

        private void LockfileFetch(Func<string> answer)
            => _service.Setup(s => s.GetTextAsync($"/v1/deploys/{DeployId}/lockfile", null, It.IsAny<CancellationToken>())).ReturnsAsync(answer);

        private void FinishedFirstTime() => _deploys.Setup(d => d.FinishAsync(DeployId, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        [Fact]
        public async Task ResultNamingAnotherTenant_IsRefused_AndChangesNothing()
        {
            Record();

            var act = () => Service().HandleAsync(Message(tenantId: "OTHER"));

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            _deploys.Verify(d => d.FinishAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Success_SetsTheLiveCommit_StoresTheBuildCounts_AndOnlyThat()
        {
            Record();
            FinishedFirstTime();
            FunctionAppBuildEntity? stored = null;
            _monitor.Setup(m => m.UpsertBuildAsync(Tenant, It.IsAny<FunctionAppBuildEntity>(), It.IsAny<CancellationToken>()))
                .Callback<string, FunctionAppBuildEntity, CancellationToken>((_, build, _) => stored = build);

            await Service().HandleAsync(Message());

            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
            stored.Should().NotBeNull();
            (stored!.Status, stored.ErrorCount, stored.WarningCount, stored.Hash).Should().Be(("succeeded", 2, 1, "h"));
            stored.ReportJson.Should().BeNull("the report is read from the service when asked, never stored");
            _service.Verify(s => s.GetTextAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData("deploy")]
        [InlineData("rollback")]
        public async Task Success_ArchivesTheFunctionPermissionsTheLiveVersionNoLongerUses(string kind)
        {
            Record(kind);
            FinishedFirstTime();

            await Service().HandleAsync(Message());

            _permissions.Verify(p => p.ReconcileAsync(Tenant, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task FailedDeploy_TouchesNoFunctionPermission()
        {
            Record();
            FinishedFirstTime();

            await Service().HandleAsync(Message(status: "failed"));

            _permissions.Verify(p => p.ReconcileAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Rollback_SwapsToThePreviousCommit_AndFetchesNoLockfile()
        {
            Record("rollback");
            FinishedFirstTime();

            await Service().HandleAsync(Message(lockfileSha256: LockfileHash));

            _tenants.Verify(t => t.SwapToPreviousAsync(Tenant, It.IsAny<CancellationToken>()), Times.Once);
            _service.Verify(s => s.GetTextAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task DuplicateDelivery_ChangesNothingAgain_AndFetchesNoLockfileItAlreadyHas()
        {
            Record();
            _deploys.SetupSequence(d => d.FinishAsync(DeployId, "succeeded", "done", null, null, It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
            _lockfiles.SetupSequence(l => l.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync((string?)null).ReturnsAsync(Lockfile);
            LockfileFetch(() => Lockfile);
            var service = Service();

            await service.HandleAsync(Message(lockfileSha256: LockfileHash));
            await service.HandleAsync(Message(lockfileSha256: LockfileHash));

            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
            _audit.Verify(a => a.WriteAsync(Tenant, "deploy.finished", It.IsAny<string?>(), It.IsAny<IReadOnlyDictionary<string, string>?>(), It.IsAny<CancellationToken>()), Times.Once);
            _lockfiles.Verify(l => l.SetAsync(Tenant, Lockfile, "b1", It.IsAny<CancellationToken>()), Times.Once);
            _service.Verify(s => s.GetTextAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Lockfile_IsFetchedFromTheService_CheckedAgainstItsHash_AndStored()
        {
            Record();
            FinishedFirstTime();
            LockfileFetch(() => Lockfile);

            await Service().HandleAsync(Message(lockfileSha256: LockfileHash.ToUpperInvariant()));

            _lockfiles.Verify(l => l.SetAsync(Tenant, Lockfile, "b1", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Lockfile_WhoseHashDiffers_IsNotStored_ButKeptAsPending()
        {
            Record();
            FinishedFirstTime();
            LockfileFetch(() => Lockfile + " ");

            await Service().HandleAsync(Message(lockfileSha256: LockfileHash));

            _lockfiles.Verify(l => l.SetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            PendingSavedFor(LockfileHash);
        }

        [Fact]
        public async Task Lockfile_WhenTheServiceIsDown_IsTriedThreeTimes_ThenKeptAsPending_AndTheDeployIsRecorded()
        {
            Record();
            FinishedFirstTime();
            _service.Setup(s => s.GetTextAsync(It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new FunctionAppException(503, FunctionAppCodes.ServiceError, "down"));

            await Service().HandleAsync(Message(lockfileSha256: LockfileHash));

            _service.Verify(s => s.GetTextAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
            PendingSavedFor(LockfileHash);
        }

        [Fact]
        public async Task RedeliveryAfterAFailedLockfileFetch_FetchesItAgain_StoresIt_AndClearsThePending_WithoutRepeatingTheOtherSteps()
        {
            Record();
            _deploys.SetupSequence(d => d.FinishAsync(DeployId, "succeeded", "done", null, null, It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
            var answers = new Queue<Func<string>>([() => throw new FunctionAppException(404, FunctionAppCodes.NotFound, "none"), () => Lockfile]);
            LockfileFetch(() => answers.Dequeue()());
            var service = Service();

            await service.HandleAsync(Message(lockfileSha256: LockfileHash));
            PendingSavedFor(LockfileHash);
            await service.HandleAsync(Message(lockfileSha256: LockfileHash));

            _lockfiles.Verify(l => l.SetAsync(Tenant, Lockfile, "b1", It.IsAny<CancellationToken>()), Times.Once);
            _pending.Verify(p => p.DeleteAsync(Tenant, null, It.IsAny<CancellationToken>()), Times.Once);
            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ANewerDeploysStoredLockfile_ClearsThePendingOneOfTheTenant()
        {
            Record();
            FinishedFirstTime();
            LockfileFetch(() => Lockfile);

            await Service().HandleAsync(Message(lockfileSha256: LockfileHash));

            _pending.Verify(p => p.DeleteAsync(Tenant, null, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task LockfileHashThatIsNotSha256_IsIgnored_NothingIsFetched()
        {
            Record();
            FinishedFirstTime();

            await Service().HandleAsync(Message(lockfileSha256: "not-a-hash"));

            _service.Verify(s => s.GetTextAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ResultThatComesBeforeOsRecordedTheDeploy_WaitsForTheRecord()
        {
            _deploys.SetupSequence(d => d.GetAsync(DeployId, It.IsAny<CancellationToken>()))
                .ReturnsAsync((FunctionAppDeployEntity?)null)
                .ReturnsAsync(new FunctionAppDeployEntity { DeployId = DeployId, TenantId = Tenant, CommitId = "c9" });
            FinishedFirstTime();

            await Service().HandleAsync(Message());

            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
            _pauses.Should().HaveCount(1);
        }

        [Fact]
        public async Task ResultOfADeployOsNeverRecorded_IsNotFound_AfterFiveTries()
        {
            var act = () => Service().HandleAsync(Message());

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(404);
            _deploys.Verify(d => d.GetAsync(DeployId, It.IsAny<CancellationToken>()), Times.Exactly(5));
        }

        [Theory]
        [InlineData("26.1.0", "26.1.0")]
        [InlineData(" 22.4.1-rc.1 ", "22.4.1-rc.1")]
        [InlineData("26.1.0; rm -rf", null)]
        [InlineData("1111111111111111111111111111111111111", null)]
        public async Task NodeVersion_IsKept_AndAnythingThatIsNotAVersionIsDropped(string sent, string? stored)
        {
            Record("rollback");
            _deploys.Setup(d => d.FinishAsync(DeployId, "failed", "done", null, stored, It.IsAny<CancellationToken>())).ReturnsAsync(true);

            await Service().HandleAsync(new FunctionDeployFinished { DeployId = DeployId, TenantId = Tenant, Status = "failed", Stage = "done", NodeVersion = sent });

            _deploys.Verify(d => d.FinishAsync(DeployId, "failed", "done", null, stored, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public void LockfileText_IsTheRawBody_OrTheTextOfAWrapper_NeverAParsedCopy()
        {
            var spaced = "{ \"lockfileVersion\": 3,\n  \"packages\": {} }\n";

            DeployLockfileService.LockfileText(spaced).Should().Be(spaced, "its hash is of the exact text");
            DeployLockfileService.LockfileText(JsonSerializer.Serialize(new { lockfile = spaced })).Should().Be(spaced);
        }

        [Fact]
        public void TheBusMessages_HaveTheTypeNamesAndQueueOfTheContract_AndReadItsJson()
        {
            // Genesis picks the consumer by the class name: a rename would silently drop every message.
            new[] { typeof(FunctionDeployFinished), typeof(FunctionServiceMonitor), typeof(FunctionTenantMinutes) }.Select(t => t.Name)
                .Should().Equal("FunctionDeployFinished", "FunctionServiceMonitor", "FunctionTenantMinutes");
            ServiceEventQueue.Name.Should().Be("blocks_logic_function_service_events");

            var finished = JsonSerializer.Deserialize<FunctionDeployFinished>(
                """{"deployId":"d1","tenantId":"T","kind":"deploy","status":"succeeded","stage":"done","nodeVersion":"26.1.0","build":{"buildId":"b","status":"succeeded","errorCount":0,"warningCount":3},"lockfileSha256":"ab"}""")!;
            (finished.DeployId, finished.Build!.WarningCount, finished.LockfileSha256).Should().Be(("d1", 3, "ab"));

            var minutes = JsonSerializer.Deserialize<FunctionTenantMinutes>(
                """{"batchId":"x","tenantId":"T","podName":"p","minutes":[{"minute":"2026-12-06T10:00:00Z","functionId":"f","podName":"p","count":2,"histogram":[1,1]}],"droppedItems":4,"forgedEvents":1}""")!;
            (minutes.TenantId, minutes.Minutes[0].Count, minutes.DroppedItems, minutes.ForgedEvents).Should().Be(("T", 2L, 4L, 1L));

            var monitor = JsonSerializer.Deserialize<FunctionServiceMonitor>(
                """{"batchId":"x","podEvents":[{"eventId":"e","tenantId":"T","kind":"restart","reason":"r","message":"m","count":1,"at":"2026-12-06T10:00:00Z"}],"auditEvents":[],"builds":[],"droppedItems":0}""")!;
            monitor.PodEvents.Single().EventId.Should().Be("e");
        }
    }
}
