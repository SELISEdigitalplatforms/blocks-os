using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Runtime;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The startup backfill of tenant snapshots: every tenant, a failing one does not stop the others, passes repeat while Redis is not ready.</summary>
    public sealed class TenantSnapshotBackfillTests
    {
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<ITenantSnapshotRefresher> _publisher = new();
        private int _pauses;

        private TenantSnapshotBackfillService Service() => new(_tenants.Object, _publisher.Object, NullLogger<TenantSnapshotBackfillService>.Instance)
        {
            Pause = (_, _) => { _pauses++; return Task.CompletedTask; },
        };

        [Fact]
        public async Task EveryTenantGetsItsSnapshot_InOnePassWhenAllWork()
        {
            _tenants.Setup(t => t.ListTenantIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(["A", "B", "C"]);
            _publisher.Setup(p => p.RefreshAsync(It.IsAny<string>(), null, It.IsAny<CancellationToken>())).ReturnsAsync(true);

            (await Service().RunAsync(CancellationToken.None)).Should().Be(0);

            foreach (var id in new[] { "A", "B", "C" }) _publisher.Verify(p => p.RefreshAsync(id, null, It.IsAny<CancellationToken>()), Times.Once);
            _pauses.Should().Be(0);
        }

        [Fact]
        public async Task OneFailingTenant_DoesNotStopTheOthers_AndIsTriedAgainInTheNextPass()
        {
            _tenants.Setup(t => t.ListTenantIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(["A", "B"]);
            _publisher.Setup(p => p.RefreshAsync("A", null, It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _publisher.SetupSequence(p => p.RefreshAsync("B", null, It.IsAny<CancellationToken>()))
                .ThrowsAsync(FunctionAppException.Unavailable("Redis is starting")).ReturnsAsync(true);

            (await Service().RunAsync(CancellationToken.None)).Should().Be(0);

            _publisher.Verify(p => p.RefreshAsync("B", null, It.IsAny<CancellationToken>()), Times.Exactly(2));
            _pauses.Should().Be(1);
        }

        [Fact]
        public async Task ARedisThatNeverComesBack_EndsAfterEightPasses_WithTheCountLeft_AndDoesNotThrow()
        {
            _tenants.Setup(t => t.ListTenantIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(["A", "B"]);
            _publisher.Setup(p => p.RefreshAsync(It.IsAny<string>(), null, It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

            (await Service().RunAsync(CancellationToken.None)).Should().Be(2);

            _publisher.Verify(p => p.RefreshAsync("A", null, It.IsAny<CancellationToken>()), Times.Exactly(8));
        }

        [Fact]
        public async Task AnUnreadableTenantList_IsTriedAgain()
        {
            _tenants.SetupSequence(t => t.ListTenantIdsAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException()).ReturnsAsync(["A"]);
            _publisher.Setup(p => p.RefreshAsync("A", null, It.IsAny<CancellationToken>())).ReturnsAsync(true);

            (await Service().RunAsync(CancellationToken.None)).Should().Be(0);

            _publisher.Verify(p => p.RefreshAsync("A", null, It.IsAny<CancellationToken>()), Times.Once);
        }
    }
}
