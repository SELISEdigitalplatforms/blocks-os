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
    /// <summary>
    /// The service's deploy result on the bus (FunctionDeployFinished): it works from the message alone (no OS deploy record
    /// needed), is idempotent by deploy id, and takes the lockfile read-only from the Function BE's FunctionDeployLockfiles row.
    /// </summary>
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
        private readonly Mock<IDeployLockfileRepository> _built = new();
        private readonly Mock<IFunctionAppAuditWriter> _audit = new();
        private readonly Mock<IFunctionPermissionService> _permissions = new();
        private FunctionAppDeployEntity? _ensured;

        public DeployFinishedServiceTests()
        {
            // The repository stores the record made from the message, or answers the one stored before.
            _deploys.Setup(d => d.EnsureAsync(It.IsAny<FunctionAppDeployEntity>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((FunctionAppDeployEntity e, CancellationToken _) => _ensured ??= e);
        }

        private DeployFinishedService Service() => new(_deploys.Object, _tenants.Object,
            new DeployFinishedParts(_monitor.Object, new DeployLockfileService(_lockfiles.Object, _built.Object) { Pause = (_, _) => Task.CompletedTask }, _audit.Object, _permissions.Object),
            NullLogger<DeployFinishedService>.Instance);

        private static FunctionDeployFinished Message(string status = "succeeded", string? lockfileSha256 = null, string tenantId = Tenant, string kind = "deploy", string? commitId = "c9") => new()
        {
            DeployId = DeployId,
            TenantId = tenantId,
            Kind = kind,
            CommitId = commitId,
            RequestedBy = "user-1",
            Status = status,
            Stage = "done",
            Build = new FunctionDeployBuild { BuildId = "b1", Status = status, Stage = "done", Hash = "h", ErrorCount = 2, WarningCount = 1 },
            LockfileSha256 = lockfileSha256,
        };

        private void BuiltRow(string lockfile, string? sha = null)
            => _built.Setup(b => b.GetAsync(Tenant, DeployId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FunctionDeployLockfileEntity { Id = DeployId, TenantId = Tenant, Sha256 = sha ?? LockfileHash, Lockfile = lockfile, At = DateTime.UtcNow });

        private void FinishedFirstTime() => _deploys.Setup(d => d.FinishAsync(DeployId, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        [Fact]
        public async Task ADeployOsNeverSaw_IsRecordedFromTheMessage_AndItsCommitBecomesLive()
        {
            FinishedFirstTime();

            await Service().HandleAsync(Message());

            _ensured.Should().NotBeNull();
            (_ensured!.TenantId, _ensured.Kind, _ensured.CommitId, _ensured.BuildId, _ensured.RequestedBy).Should().Be((Tenant, "deploy", "c9", "b1", "user-1"));
            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ResultNamingAnotherTenantThanTheStoredRecord_IsDropped_AndChangesNothing()
        {
            _ensured = new FunctionAppDeployEntity { DeployId = DeployId, TenantId = "OTHER", Kind = "deploy", CommitId = "c9" };

            await Service().HandleAsync(Message());

            _deploys.Verify(d => d.FinishAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            _tenants.Verify(t => t.SetDeployedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData("", Tenant)]
        [InlineData(DeployId, "")]
        [InlineData(DeployId, "bad*tenant")]
        public async Task AMessageWithoutAValidDeployOrTenant_IsDropped_NotRedeliveredForever(string deployId, string tenantId)
        {
            var act = () => Service().HandleAsync(new FunctionDeployFinished { DeployId = deployId, TenantId = tenantId, Status = "succeeded" });

            await act.Should().NotThrowAsync();
            _deploys.Verify(d => d.EnsureAsync(It.IsAny<FunctionAppDeployEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Success_StoresTheBuildCounts_WithoutAReport()
        {
            FinishedFirstTime();
            FunctionAppBuildEntity? stored = null;
            _monitor.Setup(m => m.UpsertBuildAsync(Tenant, It.IsAny<FunctionAppBuildEntity>(), It.IsAny<CancellationToken>()))
                .Callback<string, FunctionAppBuildEntity, CancellationToken>((_, build, _) => stored = build);

            await Service().HandleAsync(Message());

            stored.Should().NotBeNull();
            (stored!.Status, stored.ErrorCount, stored.WarningCount, stored.Hash).Should().Be(("succeeded", 2, 1, "h"));
            stored.ReportJson.Should().BeNull("the console reads the report from the Function BE");
            _built.Verify(b => b.GetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData("deploy")]
        [InlineData("rollback")]
        public async Task Success_ArchivesTheFunctionPermissionsTheLiveVersionNoLongerUses(string kind)
        {
            FinishedFirstTime();

            await Service().HandleAsync(Message(kind: kind));

            _permissions.Verify(p => p.ReconcileAsync(Tenant, "user-1", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task FailedDeploy_TouchesNoFunctionPermission_AndNoLiveCommit()
        {
            FinishedFirstTime();

            await Service().HandleAsync(Message(status: "failed"));

            _permissions.Verify(p => p.ReconcileAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            _tenants.Verify(t => t.SetDeployedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Rollback_SwapsToThePreviousCommit_AndReadsNoLockfile()
        {
            FinishedFirstTime();

            await Service().HandleAsync(Message(kind: "rollback", commitId: null, lockfileSha256: LockfileHash));

            _tenants.Verify(t => t.SwapToPreviousAsync(Tenant, It.IsAny<CancellationToken>()), Times.Once);
            _built.Verify(b => b.GetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task DuplicateDelivery_ChangesNothingAgain_AndReadsNoLockfileItAlreadyHas()
        {
            _deploys.SetupSequence(d => d.FinishAsync(DeployId, "succeeded", "done", null, null, It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
            _lockfiles.SetupSequence(l => l.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync((string?)null).ReturnsAsync(Lockfile);
            BuiltRow(Lockfile);
            var service = Service();

            await service.HandleAsync(Message(lockfileSha256: LockfileHash));
            await service.HandleAsync(Message(lockfileSha256: LockfileHash));

            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
            _built.Verify(b => b.GetAsync(Tenant, DeployId, It.IsAny<CancellationToken>()), Times.Once);
            _lockfiles.Verify(l => l.SetAsync(Tenant, Lockfile, "b1", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Lockfile_IsReadFromTheFunctionBeRow_CheckedAgainstItsHash_AndStored()
        {
            FinishedFirstTime();
            BuiltRow(Lockfile);

            await Service().HandleAsync(Message(lockfileSha256: LockfileHash.ToUpperInvariant()));

            _lockfiles.Verify(l => l.SetAsync(Tenant, Lockfile, "b1", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Lockfile_WhoseTextDoesNotHashToTheMessage_IsNotStored_AndTheResultStillCounts()
        {
            FinishedFirstTime();
            BuiltRow(Lockfile.Replace("3", "2", StringComparison.Ordinal));

            await Service().HandleAsync(Message(lockfileSha256: LockfileHash));

            _lockfiles.Verify(l => l.SetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Lockfile_RowNotThereYet_IsWaitedFor_ThenSkipped_WithoutThrowing_BecauseGenesisDoesNotRedeliver()
        {
            FinishedFirstTime();

            var act = () => Service().HandleAsync(Message(lockfileSha256: LockfileHash));

            await act.Should().NotThrowAsync();
            _built.Verify(b => b.GetAsync(Tenant, DeployId, It.IsAny<CancellationToken>()), Times.Exactly(6));
            _lockfiles.Verify(l => l.SetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Lockfile_RowThatArrivesWhileWaiting_IsStored()
        {
            FinishedFirstTime();
            _built.SetupSequence(b => b.GetAsync(Tenant, DeployId, It.IsAny<CancellationToken>()))
                .ReturnsAsync((FunctionDeployLockfileEntity?)null)
                .ReturnsAsync(new FunctionDeployLockfileEntity { Id = DeployId, TenantId = Tenant, Sha256 = LockfileHash, Lockfile = Lockfile });

            await Service().HandleAsync(Message(lockfileSha256: LockfileHash));

            _lockfiles.Verify(l => l.SetAsync(Tenant, Lockfile, "b1", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Redelivery_AfterTheRowArrived_StoresTheLockfile_WithoutRepeatingTheOtherSteps()
        {
            _deploys.SetupSequence(d => d.FinishAsync(DeployId, "succeeded", "done", null, null, It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
            var service = Service();
            await service.HandleAsync(Message(lockfileSha256: LockfileHash));

            BuiltRow(Lockfile);
            await service.HandleAsync(Message(lockfileSha256: LockfileHash));

            _lockfiles.Verify(l => l.SetAsync(Tenant, Lockfile, "b1", It.IsAny<CancellationToken>()), Times.Once);
            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task LockfileHashThatIsNotSha256_IsIgnored_NothingIsRead()
        {
            FinishedFirstTime();

            await Service().HandleAsync(Message(lockfileSha256: "abc"));

            _built.Verify(b => b.GetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData("26.1.0", "26.1.0")]
        [InlineData(" 22.4.1-rc.1 ", "22.4.1-rc.1")]
        [InlineData("26.1.0; rm -rf", null)]
        [InlineData("1111111111111111111111111111111111111", null)]
        public async Task NodeVersion_IsKept_AndAnythingThatIsNotAVersionIsDropped(string sent, string? stored)
        {
            _deploys.Setup(d => d.FinishAsync(DeployId, "failed", "done", null, stored, It.IsAny<CancellationToken>())).ReturnsAsync(true);

            await Service().HandleAsync(new FunctionDeployFinished { DeployId = DeployId, TenantId = Tenant, Kind = "rollback", Status = "failed", Stage = "done", NodeVersion = sent });

            _deploys.Verify(d => d.FinishAsync(DeployId, "failed", "done", null, stored, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public void TheBusMessages_HaveTheTypeNamesAndQueueOfTheContract_AndReadItsJson()
        {
            // Genesis picks the consumer by the class name: a rename would silently drop every message.
            new[] { typeof(FunctionDeployFinished), typeof(FunctionServiceMonitor), typeof(FunctionTenantMinutes) }.Select(t => t.Name)
                .Should().Equal("FunctionDeployFinished", "FunctionServiceMonitor", "FunctionTenantMinutes");
            ServiceEventQueue.Name.Should().Be("blocks_logic_function_service_events");

            var finished = JsonSerializer.Deserialize<FunctionDeployFinished>(
                """{"deployId":"d1","tenantId":"T","kind":"deploy","commitId":"c1","requestedBy":"u1","requestedAt":"2026-12-06T10:00:00Z","status":"succeeded","stage":"done","nodeVersion":"26.1.0","build":{"buildId":"b","status":"succeeded","errorCount":0,"warningCount":3},"lockfileSha256":"ab"}""")!;
            (finished.DeployId, finished.CommitId, finished.RequestedBy, finished.Build!.WarningCount, finished.LockfileSha256).Should().Be(("d1", "c1", "u1", 3, "ab"));
            finished.RequestedAt.Should().Be(new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc));

            var minutes = JsonSerializer.Deserialize<FunctionTenantMinutes>(
                """{"batchId":"x","tenantId":"T","podName":"p","minutes":[{"minute":"2026-12-06T10:00:00Z","functionId":"f","podName":"p","count":2,"histogram":[1,1]}],"droppedItems":4,"forgedEvents":1}""")!;
            (minutes.TenantId, minutes.Minutes[0].Count, minutes.DroppedItems, minutes.ForgedEvents).Should().Be(("T", 2L, 4L, 1L));

            var monitor = JsonSerializer.Deserialize<FunctionServiceMonitor>(
                """{"batchId":"x","podEvents":[{"eventId":"e","tenantId":"T","kind":"restart","reason":"r","message":"m","count":1,"at":"2026-12-06T10:00:00Z"}],"auditEvents":[],"builds":[],"droppedItems":0}""")!;
            monitor.PodEvents.Single().EventId.Should().Be("e");
        }
    }
}
