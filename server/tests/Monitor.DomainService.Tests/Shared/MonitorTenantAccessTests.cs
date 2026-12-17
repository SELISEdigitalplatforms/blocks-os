using Blocks.Genesis.Entities.Monitor;
using FluentAssertions;
using Monitor.DomainService.Shared.Utilities;
using Monitor.DomainService.Tests.AlertRecipients;

namespace Monitor.DomainService.Tests.Shared
{
    // Pen-test #222, #223, #227, #229, #230: monitor reads must stay inside the caller's own project.
    public class MonitorTenantAccessTests
    {
        [Theory]
        [InlineData("tenant-a", false)]
        [InlineData("tenant-b", true)]
        [InlineData("TENANT-A", true)]
        [InlineData("", true)]
        [InlineData(null, true)]
        public void IsForeignProject_ComparesWithTheCallersTenant(string? projectKey, bool expected)
        {
            try
            {
                Caller.Set("tenant-a");
                MonitorTenantAccess.IsForeignProject(projectKey).Should().Be(expected);
            }
            finally
            {
                Caller.Clear();
            }
        }

        [Fact]
        public void IsForeignProject_WithoutACaller_RefusesNothing()
        {
            Caller.Clear();
            MonitorTenantAccess.IsForeignProject("tenant-b").Should().BeFalse();
        }

        [Theory]
        [InlineData("tenant-a", MonitorSourceTypes.DeployedServices, false)]
        [InlineData("tenant-b", MonitorSourceTypes.DeployedServices, true)]
        [InlineData("tenant-b", MonitorSourceTypes.ExternalServices, true)]
        [InlineData("tenant-b", MonitorSourceTypes.OtherServices, true)]
        [InlineData("tenant-b", MonitorSourceTypes.BlocksServices, false)]
        [InlineData("tenant-b", MonitorSourceTypes.Infrastructure, false)]
        [InlineData(null, MonitorSourceTypes.DeployedServices, false)]
        public void IsHiddenFromCaller_HidesOnlyAnotherProjectsOwnMonitors(string? monitorTenant, MonitorSourceTypes sourceType, bool expected)
        {
            var monitor = new MonitorConfiguration { ItemId = "m1", TenantId = monitorTenant, MonitorSourceType = sourceType };
            try
            {
                Caller.Set("tenant-a");
                MonitorTenantAccess.IsHiddenFromCaller(monitor).Should().Be(expected);
            }
            finally
            {
                Caller.Clear();
            }
        }

        [Fact]
        public void IsHiddenFromCaller_WithoutACaller_RefusesNothing()
        {
            Caller.Clear();
            var monitor = new MonitorConfiguration { ItemId = "m1", TenantId = "tenant-b", MonitorSourceType = MonitorSourceTypes.DeployedServices };
            MonitorTenantAccess.IsHiddenFromCaller(monitor).Should().BeFalse();
        }
    }
}
