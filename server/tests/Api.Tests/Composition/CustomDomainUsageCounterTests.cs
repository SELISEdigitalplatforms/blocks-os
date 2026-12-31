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

    private static ActionExecutingContext Executing(string? domain) => Executing(new ConfigureDomainRequest { CookieDomain = domain! });

    private static ActionExecutingContext Saving(ApplicationAction action, string? domain, string? previous = null) => Executing(new UpdateProjectRequest
    {
        Action = action,
        Application = domain is null ? null! : new Application { Domain = domain, CookieDomain = "example.com" },
        ApplicationDomain = previous,
    });

    private static ActionExecutingContext Executing(object request)
    {
        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var arguments = new Dictionary<string, object?> { ["request"] = request };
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

    [Theory]
    [InlineData(ApplicationAction.Add, null)]
    [InlineData(ApplicationAction.Edit, "https://abc.dev.slsblx.com")]
    [InlineData(ApplicationAction.Edit, "https://both.example.com")]
    [InlineData(ApplicationAction.Edit, "https://unknown.example.com")]
    public async Task Saving_a_new_custom_domain_is_counted(ApplicationAction action, string? previous)
    {
        using var _ = new BlocksTestContext(tenantId: "Dgroup");
        Project(
            Env("Dgroup", App("https://abc.dev.slsblx.com", DomainType.PlatformSubdomain), App("https://both.example.com")),
            Env("Pgroup", App("https://both.example.com")));

        var count = await Counter().CountAsync(Saving(action, "https://new.example.com", previous), CancellationToken.None);

        count.AddsNothing.Should().BeFalse();
        count.Current.Should().Be(1);
    }

    [Fact]
    public async Task The_first_custom_domain_is_counted_against_none_in_use()
    {
        using var _ = new BlocksTestContext(tenantId: "Dgroup");
        Project(Env("Dgroup", App("https://abc.dev.slsblx.com", DomainType.PlatformSubdomain)));

        var count = await Counter().CountAsync(Saving(ApplicationAction.Add, "https://new.example.com"), CancellationToken.None);

        count.AddsNothing.Should().BeFalse();
        count.Current.Should().Be(0);
    }

    [Theory]
    [InlineData(ApplicationAction.Add, "https://App.example.com/", null)]
    [InlineData(ApplicationAction.Edit, "https://app.example.com", "https://app.example.com")]
    [InlineData(ApplicationAction.Edit, "https://renamed.example.com", "https://app.example.com")]
    [InlineData(ApplicationAction.Add, "https://xyz.seliseblocks.com", null)]
    [InlineData(ApplicationAction.Delete, null, "https://app.example.com")]
    [InlineData(ApplicationAction.Add, null, null)]
    public async Task A_save_that_adds_no_custom_domain_adds_nothing(ApplicationAction action, string? domain, string? previous)
    {
        using var _ = new BlocksTestContext(tenantId: "Dgroup");
        Project(Env("Dgroup", App("https://app.example.com")));

        var count = await Counter().CountAsync(Saving(action, domain, previous), CancellationToken.None);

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
