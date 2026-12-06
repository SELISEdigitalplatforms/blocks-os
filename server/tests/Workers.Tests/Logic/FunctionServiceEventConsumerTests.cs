using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Events;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Service;
using Logic.Worker.Consumers.Functions;
using Moq;

namespace Workers.Tests.LogicHost
{
    /// <summary>
    /// The three consumers of the blocks-functions service's events pass the message to the OS service that owns the rule,
    /// and let a failure go on (Genesis logs it; a bus that redelivers gets the message again, and every handler is safe
    /// to run twice).
    /// </summary>
    public class FunctionServiceEventConsumerTests
    {
        [Fact]
        public async Task DeployFinished_GoesToTheDeployService()
        {
            var deploys = new Mock<IDeployFinishedService>();
            var message = new FunctionDeployFinished { DeployId = "d1", TenantId = "T" };

            await new FunctionDeployFinishedConsumer(deploys.Object).Consume(message);

            deploys.Verify(d => d.HandleAsync(message, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task DeployFinished_ThatFails_ThrowsSoItIsNotLost()
        {
            var deploys = new Mock<IDeployFinishedService>();
            deploys.Setup(d => d.HandleAsync(It.IsAny<FunctionDeployFinished>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new FunctionAppException(503, FunctionAppCodes.ServiceError, "lockfile fetch failed"));

            var act = () => new FunctionDeployFinishedConsumer(deploys.Object).Consume(new FunctionDeployFinished { DeployId = "d1" });

            await act.Should().ThrowAsync<FunctionAppException>();
        }

        [Fact]
        public async Task ServiceMonitor_AndTenantMinutes_GoToTheMonitorIntake()
        {
            var monitor = new Mock<IFunctionAppMonitorIntakeService>();
            var service = new FunctionServiceMonitor { BatchId = "b1" };
            var minutes = new FunctionTenantMinutes { BatchId = "b2", TenantId = "T" };

            await new FunctionServiceMonitorConsumer(monitor.Object).Consume(service);
            await new FunctionTenantMinutesConsumer(monitor.Object).Consume(minutes);

            monitor.Verify(m => m.StoreServiceBatchAsync(service, It.IsAny<CancellationToken>()), Times.Once);
            monitor.Verify(m => m.StoreTenantMinutesAsync(minutes, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task MonitorMessage_ThatFails_ThrowsSoItIsNotLost()
        {
            var monitor = new Mock<IFunctionAppMonitorIntakeService>();
            monitor.Setup(m => m.StoreTenantMinutesAsync(It.IsAny<FunctionTenantMinutes>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

            var act = () => new FunctionTenantMinutesConsumer(monitor.Object).Consume(new FunctionTenantMinutes { BatchId = "b" });

            await act.Should().ThrowAsync<TimeoutException>();
        }
    }
}
