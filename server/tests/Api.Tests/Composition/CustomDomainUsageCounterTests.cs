using Api.Composition.BillingGuard;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Blocks.TestSupport;
using FluentAssertions;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Moq;

namespace Api.Tests.Composition;

/// <summary>The custom domains billing's os.domain.configure rule counts: distinct custom domains across the project's environments.</summary>
public sealed class CustomDomainUsageCounterTests
{
    private readonly Mock<ITenants> _tenants = new();
    private readonly Mock<IProjectRepository> _projects = new();

    private static Applications App(string domain, DomainType type = DomainType.Custom) => new() { Domain = domain, DomainType = type };

    private static ActionExecutingContext Executing(string? domain)
    {
        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var arguments = new Dictionary<string, object?> { ["request"] = new ConfigureDomainRequest { CookieDomain = domain! } };
        return new ActionExecutingContext(action, [], arguments, controller: new object());
    }

    private static Tenant Env(string tenantId, params Applications[] applications) => new()
    {
        DbConnectionString = "mongodb://x",
        JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
        TenantId = tenantId,
        TenantGroupId = "group",
        Applications = applications.ToList(),
    };

    private void Project(params Tenant[] environments)
    {
        _tenants.Setup(t => t.GetTenantByID("Dgroup")).Returns(environments[0]);
        _projects.Setup(p => p.GetByGroupIdAsync("group")).ReturnsAsync(environments.ToList());
    }

    private CustomDomainUsageCounter Counter() => new(_tenants.Object, _projects.Object);

    [Fact]
    public async Task Counts_the_distinct_custom_domains_of_every_environment_and_not_the_platform_ones()
    {
        using var _ = new BlocksTestContext(tenantId: "Dgroup");
        Project(
            Env("Dgroup", App("https://abc.dev.slsblx.com", DomainType.PlatformSubdomain), App("https://app.example.com")),
            Env("Pgroup", App("APP.example.com/"), App("shop.example.com")));

        var count = await Counter().CountAsync(Executing("new.example.com"), CancellationToken.None);

        count.AddsNothing.Should().BeFalse();
        count.Current.Should().Be(2);
    }

    [Fact]
    public async Task A_domain_the_project_already_has_adds_nothing()
    {
        using var _ = new BlocksTestContext(tenantId: "Dgroup");
        Project(Env("Dgroup", App("https://app.example.com")));

        var count = await Counter().CountAsync(Executing("https://App.Example.com"), CancellationToken.None);

        count.AddsNothing.Should().BeTrue();
    }

    [Fact]
    public async Task An_unknown_environment_is_not_counted()
    {
        using var _ = new BlocksTestContext(tenantId: "missing");

        var count = await Counter().CountAsync(Executing("app.example.com"), CancellationToken.None);

        count.Should().Be(Blocks.Billing.BillingUsageCount.NotCounted);
    }
}
