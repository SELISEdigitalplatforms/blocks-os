using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The lockfiles OS could not fetch when the deploy result came: kept per tenant, tried again every minute, given up after 24 hours.</summary>
    public sealed class PendingLockfileTests : IClassFixture<MongoIntegrationFixture>
    {
        private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        private readonly MongoIntegrationFixture _mongo;
        private readonly Mock<IPendingLockfileRepository> _pending = new();
        private readonly Mock<IDeployLockfileService> _lockfiles = new();

        public PendingLockfileTests(MongoIntegrationFixture mongo) => _mongo = mongo;

        private PendingLockfileRetryService Retry()
        {
            var clock = new Mock<TimeProvider>();
            clock.Setup(c => c.GetUtcNow()).Returns(new DateTimeOffset(Now));
            return new PendingLockfileRetryService(_pending.Object, _lockfiles.Object, NullLogger<PendingLockfileRetryService>.Instance, clock.Object);
        }

        private static FunctionAppPendingLockfileEntity Item(string tenant, string deploy, TimeSpan age)
            => new() { TenantId = tenant, DeployId = deploy, BuildId = "b", Sha256 = "abc", CreatedAt = Now - age };

        [Fact]
        public async Task ARetry_StoresTheLockfile_AndClearsThatDeploysPending()
        {
            _pending.Setup(p => p.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Item("T1", "d1", TimeSpan.FromMinutes(5))]);

            (await Retry().RunOnceAsync(CancellationToken.None)).Should().Be(1);

            _lockfiles.Verify(l => l.StoreAsync("T1", "d1", "b", "abc", 1, It.IsAny<CancellationToken>()), Times.Once);
            _pending.Verify(p => p.DeleteAsync("T1", "d1", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task AFailingRetry_KeepsThePending_AndOtherTenantsAreStillTried()
        {
            _pending.Setup(p => p.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Item("T1", "d1", TimeSpan.FromMinutes(5)), Item("T2", "d2", TimeSpan.FromMinutes(5))]);
            _lockfiles.Setup(l => l.StoreAsync("T1", It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new FunctionAppException(503, FunctionAppCodes.ServiceError, "down"));

            (await Retry().RunOnceAsync(CancellationToken.None)).Should().Be(1);

            _pending.Verify(p => p.DeleteAsync("T1", It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            _pending.Verify(p => p.DeleteAsync("T2", "d2", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task APendingOlderThan24Hours_IsGivenUp_WithoutAFetch()
        {
            _pending.Setup(p => p.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Item("T1", "d1", TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1))]);

            (await Retry().RunOnceAsync(CancellationToken.None)).Should().Be(0);

            _lockfiles.VerifyNoOtherCalls();
            _pending.Verify(p => p.DeleteAsync("T1", "d1", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ANewerDeploy_ReplacesThePending_AndAnOldDeploysDeleteLeavesTheNewerOne()
        {
            var repository = new PendingLockfileRepository(_mongo.DbContextProvider);
            var tenant = "T" + Guid.NewGuid().ToString("N")[..10];

            await repository.SetAsync(Item(tenant, "d1", TimeSpan.Zero));
            await repository.SetAsync(Item(tenant, "d2", TimeSpan.Zero));
            await repository.DeleteAsync(tenant, "d1");

            (await repository.ListAsync()).Should().ContainSingle(p => p.TenantId == tenant && p.DeployId == "d2");

            await repository.DeleteAsync(tenant);
            (await repository.ListAsync()).Should().NotContain(p => p.TenantId == tenant);
        }
    }
}
