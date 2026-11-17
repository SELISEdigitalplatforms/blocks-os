using Blocks.DataAccess;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Api.Tests;

/// <summary>
/// The Api's container builds with <c>ValidateOnBuild</c> and <c>ValidateScopes</c> (set by <see cref="ApiFactory"/>),
/// and every controller can be created from a request scope.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ServiceProviderTests(ApiFactory api)
{
    [Fact]
    public void Container_builds_with_ValidateOnBuild_and_ValidateScopes()
    {
        // ApiFactory.ConfigureWebHost turns both on; building the host would have thrown otherwise.
        api.Services.GetRequiredService<IHostEnvironment>().Should().NotBeNull();
        api.Services.GetRequiredService<IBlocksDataAccess>().Should().NotBeNull();
    }

    [Fact]
    public void Every_controller_resolves_from_a_request_scope()
    {
        var controllers = api.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
            .Select(a => a.ControllerTypeInfo.AsType())
            .Distinct()
            .ToList();

        controllers.Should().NotBeEmpty();
        using var scope = api.Services.CreateScope();
        foreach (var type in controllers)
        {
            var create = () => ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
            create.Should().NotThrow($"{type.FullName} must resolve");
        }
    }

    [Fact]
    public void Release_driver_is_registered_once()
    {
        ((FakeReleaseDriverRegistration)Api.Composition.SharedRegistrations.ReleaseDriver).Calls.Should().Be(1);
    }
}
