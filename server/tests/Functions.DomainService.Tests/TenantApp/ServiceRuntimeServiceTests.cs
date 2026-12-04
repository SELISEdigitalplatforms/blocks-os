using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Runtime;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The service's Redis door routes: snapshot and forwarded monitor batches, both behind the service tokens.</summary>
    public sealed class ServiceRuntimeServiceTests
    {
        private const string TenantId = "TENANTA";
        private readonly Mock<IServiceCallerAuthenticator> _auth = new();
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IBootstrapComposer> _composer = new();
        private readonly Mock<IFunctionAppMonitorIntakeService> _monitor = new();

        private ServiceRuntimeService Service() => new(_auth.Object, _tenants.Object, _composer.Object, _monitor.Object);

        [Fact]
        public async Task Snapshot_ChecksTheCallbackToken_ThenComposes()
        {
            var tenant = new FunctionAppTenantEntity { TenantId = TenantId };
            var snapshot = new TenantSnapshot { SecretNames = ["A"] };
            _tenants.Setup(t => t.GetAsync(TenantId, It.IsAny<CancellationToken>())).ReturnsAsync(tenant);
            _composer.Setup(c => c.ComposeSnapshotAsync(tenant, It.IsAny<CancellationToken>())).ReturnsAsync(snapshot);

            (await Service().SnapshotAsync("token", TenantId)).Should().BeSameAs(snapshot);
            _auth.Verify(a => a.RequireCallback("token"), Times.Once);
        }

        [Fact]
        public async Task Snapshot_RefusesABadTokenBeforeAnyRead()
        {
            _auth.Setup(a => a.RequireCallback(It.IsAny<string?>())).Throws(FunctionAppException.Unauthorized());

            await Service().Invoking(s => s.SnapshotAsync("wrong", TenantId)).Should().ThrowAsync<FunctionAppException>();
            _tenants.Verify(t => t.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("bad id!")]
        public async Task Snapshot_RefusesAnInvalidTenantId(string? tenantId)
        {
            await Service().Invoking(s => s.SnapshotAsync("token", tenantId)).Should().ThrowAsync<FunctionAppException>();
        }

        [Fact]
        public async Task Snapshot_UnknownTenant_IsNotFound()
        {
            var act = () => Service().SnapshotAsync("token", TenantId);
            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(404);
        }

        [Fact]
        public async Task Monitor_ChecksTheMonitorToken_AndStoresForTheGivenTenant()
        {
            var batch = new TenantMonitorBatch();

            await Service().StoreMonitorAsync("token", TenantId, batch);

            _auth.Verify(a => a.RequireMonitor("token"), Times.Once);
            _monitor.Verify(m => m.StoreTenantBatchAsync(TenantId, batch, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Monitor_WithoutABatch_IsABadRequest()
        {
            await Service().Invoking(s => s.StoreMonitorAsync("token", TenantId, null)).Should().ThrowAsync<FunctionAppException>();
        }
    }
}
