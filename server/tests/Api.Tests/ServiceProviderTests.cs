using Blocks.DataAccess;
using FluentAssertions;
using Identifier.DomainService.Projects;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;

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

    [Fact]
    public void Billing_driver_is_registered_and_started_once()
    {
        var billing = (FakeBillingDriverRegistration)Api.Composition.SharedRegistrations.Billing;
        billing.Calls.Should().Be(1);
        billing.Starts.Should().Be(1);
    }

    [Fact]
    public async Task The_domain_guard_asks_Release_through_its_adapter_from_the_root_provider()
    {
        // H13, C19: the project service is a singleton, so the adapter is resolved from the root and must reach the
        // scoped driver only through a scope of its own; ValidateScopes would throw on a captive dependency.
        api.ServiceDescriptors.Should().ContainSingle(d => d.ServiceType == typeof(IRepositoryDomainUsage))
            .Which.ImplementationType.Should().Be(typeof(Api.Composition.Os.RepositoryDomainUsageAdapter));
        FakeReleaseDriverRegistration.Driver
            .Setup(d => d.GetCustomDomainUsageAsync("guard-tenant", "https://guard.example.online"))
            .ReturnsAsync(new ReleaseDriver.BaseApiResponse
            {
                IsSuccess = true,
                Data = new ReleaseDriver.CustomDomainUsage { InUse = true, RepoName = "org/guard" }
            });

        var usage = await api.Services.GetRequiredService<IRepositoryDomainUsage>()
            .GetUsageAsync("guard-tenant", "https://guard.example.online");

        usage.Should().Be(new RepositoryDomainUsageResult(Checked: true, InUse: true, RepoName: "org/guard"));
    }

    [Fact]
    public void Data_access_is_registered_once()
    {
        api.ServiceDescriptors.Count(d => d.ServiceType == typeof(IBlocksDataAccess)).Should().Be(1);
    }

    [Fact]
    public void The_Api_binds_no_message_consumer()
    {
        // Genesis's ConfigureWorker adds these; the Api calls ConfigureServices only (design §7.3).
        string[] workers = ["RabbitMessageWorker", "AzureMessageWorker"];
        api.ServiceDescriptors
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType?.Name ?? d.ImplementationInstance?.GetType().Name ?? string.Empty)
            .Should().NotContain(workers);

        string[] consumerTypes = ["Blocks.Genesis.Consumer", "Blocks.Genesis.RoutingTable"];
        api.ServiceDescriptors.Select(d => d.ServiceType.FullName).Should().NotContain(consumerTypes);
    }
}
