using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Access;
using Functions.DomainService.TenantApp.Audit;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// The console's record of a deploy that succeeded (<c>POST functionapp/live</c>): the live commit once per deploy id,
    /// the build's lockfile, the permission reconcile, and the refusals.
    /// </summary>
    public sealed class DeployResultServiceTests
    {
        private const string Tenant = "TENANTA";
        private const string Actor = "u1";
        private const string DeployId = "d0123456789abcdef0123";
        private const string Commit = "c2";
        private const string OldCommit = "c1";
        private const string Deploy = DeployResultService.DeployKind;
        private const string Lock = """{ "lockfileVersion": 3, "packages": {} }""";

        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IWorkspaceCommitRepository> _commits = new();
        private readonly Mock<IFunctionAppLockfileRepository> _lockfiles = new();
        private readonly Mock<IFunctionPermissionService> _permissions = new();
        private readonly Mock<IFunctionAppAuditWriter> _audit = new();

        public DeployResultServiceTests()
        {
            _commits.Setup(c => c.GetAsync(Tenant, Commit, It.IsAny<CancellationToken>())).ReturnsAsync(new WorkspaceCommitEntity { Id = Commit });
        }

        private DeployResultService Service() => new(_tenants.Object, _commits.Object, _lockfiles.Object, _permissions.Object, _audit.Object);

        private void Recorded(bool changed)
            => _tenants.Setup(t => t.RecordLiveAsync(Tenant, DeployId, Commit, Actor, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LiveCommitChange(new FunctionAppTenantEntity { TenantId = Tenant, DeployedCommitId = Commit, PreviousCommitId = OldCommit, LiveDeployIds = [DeployId] }, changed));

        [Fact]
        public async Task ADeploy_RecordsTheLiveCommit_StoresTheLockfile_ReconcilesAndAuditsOnce()
        {
            Recorded(changed: true);

            var view = await Service().RecordLiveAsync(Tenant, new RecordLiveRequest(DeployId, Deploy, Commit, Lock), Actor);

            view.DeployedCommitId.Should().Be(Commit);
            view.LiveDeployId.Should().Be(DeployId);
            _lockfiles.Verify(l => l.SetAsync(Tenant, Lock, null, It.IsAny<CancellationToken>()), Times.Once);
            _permissions.Verify(p => p.ReconcileAsync(Tenant, Actor, It.IsAny<CancellationToken>()), Times.Once);
            _audit.Verify(a => a.WriteAsync(Tenant, "deploy.live", Actor, It.Is<IReadOnlyDictionary<string, string>>(d => d["deployId"] == DeployId), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ARepeatedRecord_IsNotAuditedAgain_ButStillFinishesTheIdempotentSteps()
        {
            // A retry after a failure between the steps must still store the lockfile and reconcile.
            Recorded(changed: false);

            await Service().RecordLiveAsync(Tenant, new RecordLiveRequest(DeployId, Deploy, Commit, Lock), Actor);

            _lockfiles.Verify(l => l.SetAsync(Tenant, Lock, null, It.IsAny<CancellationToken>()), Times.Once);
            _permissions.Verify(p => p.ReconcileAsync(Tenant, Actor, It.IsAny<CancellationToken>()), Times.Once);
            _audit.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task AnUnknownCommit_Answers404_AndRecordsNothing()
        {
            var act = () => Service().RecordLiveAsync(Tenant, new RecordLiveRequest(DeployId, Deploy, "nope", null), Actor);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(404);
            _tenants.VerifyNoOtherCalls();
            _lockfiles.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData("not-a-deploy", Deploy, Commit, null)]
        [InlineData(DeployId, "build", Commit, null)]
        [InlineData(DeployId, Deploy, null, null)]
        [InlineData(DeployId, "rollback", null, null)]
        [InlineData(DeployId, "rollback", Commit, Lock)]
        [InlineData(DeployId, Deploy, Commit, """{ "lockfileVersion": 1 }""")]
        public async Task ABadRequest_Answers400_AndRecordsNothing(string deployId, string kind, string? commitId, string? lockfile)
        {
            var act = () => Service().RecordLiveAsync(Tenant, new RecordLiveRequest(deployId, kind, commitId, lockfile), Actor);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            _tenants.VerifyNoOtherCalls();
        }

        [Fact]
        public void ANewLiveCommit_MakesTheOldLiveOneThePrevious()
            => FunctionAppTenantRepository.PreviousAfter(new FunctionAppTenantEntity { DeployedCommitId = OldCommit, PreviousCommitId = "c0" }, Commit).Should().Be(OldCommit);

        [Fact]
        public void TheLiveCommitStayingLive_KeepsThePreviousOne()
            => FunctionAppTenantRepository.PreviousAfter(new FunctionAppTenantEntity { DeployedCommitId = Commit, PreviousCommitId = OldCommit }, Commit).Should().Be(OldCommit);
    }
}
