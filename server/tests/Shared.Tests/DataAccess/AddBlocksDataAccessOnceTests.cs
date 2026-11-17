using FluentAssertions;
using Blocks.DataAccess;
using Microsoft.Extensions.DependencyInjection;

namespace Shared.Tests.DataAccess;

public class AddBlocksDataAccessOnceTests
{
    [Fact]
    public void Calling_twice_registers_once()
    {
        var services = new ServiceCollection();

        services.AddBlocksDataAccessOnce();
        var afterFirst = services.Count;
        services.AddBlocksDataAccessOnce();

        // Genesis AddBlocksDataAccess is not idempotent; the guard must keep the second call from re-running it.
        services.Count.Should().Be(afterFirst);
        services.Count(d => d.ServiceType == typeof(IBlocksDataAccess)).Should().Be(1);
    }

    [Fact]
    public void Registers_the_wrapper_and_the_built_in_notification_sender()
    {
        var services = new ServiceCollection();

        services.AddBlocksDataAccessOnce();

        services.Should().Contain(d => d.ServiceType == typeof(IBlocksDataAccess) && d.ImplementationType == typeof(BlocksDataAccess));
        services.Should().Contain(d => d.ServiceType == typeof(Blocks.DataAccess.Notifications.IBuiltInNotificationSender));
    }
}
