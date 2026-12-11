using FluentAssertions;
using Functions.DomainService.TenantApp.Playground;

namespace Functions.DomainService.Tests.TenantApp
{
    public sealed class PlaygroundSavedListTests
    {
        [Fact]
        public async Task List_CarriesTheSavedRequestCap_TheConsoleShowsAsCountOfMax()
        {
            var saved = new SavedRequestService(new FakeSavedRequestRepository());

            var list = await saved.ListAsync("TENANTA");

            list.MaxRequests.Should().Be(PlaygroundLimits.MaxRequests);
        }
    }
}
