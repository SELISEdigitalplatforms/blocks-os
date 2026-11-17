using Blocks.Genesis;
using Localization.DomainService.Services.UilmStorage;
using Localization.Worker.Consumers;
using Moq;
using Xunit;

namespace Workers.Tests.LocalizationHost;

/// <summary>
/// <c>UilmMaintenanceServiceTests.Consumer_PassesTheSchedulePayloadToTheService</c> lived inside a domain-service test
/// file at the cut-off; it needs the worker's consumer, so it moved here.
/// </summary>
public class MaintenanceConsumerTests
{
    private const string Payload = "{\"task\":\"uilm-maintenance\"}";

    [Fact]
    public async Task Consumer_PassesTheSchedulePayloadToTheService()
    {
        var service = new Mock<IUilmMaintenanceService>();

        await new UilmMaintenanceConsumer(service.Object).Consume(new PublishScheduleCommand { Payload = Payload });

        service.Verify(s => s.RunAsync(Payload), Times.Once);
    }
}
