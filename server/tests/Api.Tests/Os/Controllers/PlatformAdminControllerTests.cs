using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Api.Controllers.Os;
using Blocks.Genesis;
using FluentAssertions;
using Identifier.DomainService.PlatformAdmin;
using Identifier.DomainService.PlatformAdmin.Access;
using Identifier.DomainService.PlatformAdmin.Certificates;
using Identifier.DomainService.PlatformAdmin.Tenants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace Api.Tests.Os.Controllers;

/// <summary>The platform admin controllers: their guards, and the policy in the real pipeline.</summary>
public sealed class PlatformAdminControllerTests
{
    private static readonly Type[] PlatformAdminEndpointControllers = typeof(PlatformAdminTenantsController).Assembly
        .GetTypes()
        .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract
            && t.Name.StartsWith("PlatformAdmin", StringComparison.Ordinal)
            // The menu question: any signed-in caller may ask it (it answers false), so it carries [Authorize] only.
            && t != typeof(PlatformAdminController))
        .ToArray();

    [Fact]
    public void Every_platform_admin_controller_carries_the_policy_on_the_class()
    {
        // At class level, so an action added later is covered without anyone remembering to.
        PlatformAdminEndpointControllers.Should().NotBeEmpty();
        foreach (var controller in PlatformAdminEndpointControllers)
        {
            controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                .Should().Contain(a => a.Policy == PlatformAdminPolicy.Name, $"{controller.Name} must carry the platform admin policy");
            controller.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        }
    }

    [Fact]
    public void Every_platform_admin_action_carries_a_platform_admin_permission()
    {
        foreach (var controller in PlatformAdminEndpointControllers)
        {
            var actions = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            actions.Should().NotBeEmpty();
            foreach (var action in actions)
            {
                action.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
                action.GetCustomAttributes<ProtectedEndPointAttribute>()
                    .Should().ContainSingle($"{controller.Name}.{action.Name} needs its own permission")
                    .Which.ResourceName.Should().StartWith("blocks-os::platform-admin::");
            }
        }
    }

    [Fact]
    public void The_menu_question_needs_a_signed_in_caller()
    {
        typeof(PlatformAdminController).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(PlatformAdminController).GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
    }

    [Fact]
    public async Task List_answers_400_for_a_refused_request_and_200_otherwise()
    {
        var service = new Mock<IPlatformTenantService>();
        service.Setup(s => s.GetTenantsAsync(It.Is<GetPlatformTenantsRequest>(r => r.PageSize == 0), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetPlatformTenantsResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["PageSize"] = "bad" } });
        service.Setup(s => s.GetTenantsAsync(It.Is<GetPlatformTenantsRequest>(r => r.PageSize == 20), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetPlatformTenantsResponse { IsSuccess = true, TotalCount = 1, Tenants = [new PlatformTenantItem { TenantId = "T1" }] });
        var controller = new PlatformAdminTenantsController(service.Object, Mock.Of<ITenantCertificateRenewalService>());

        (await controller.List(new GetPlatformTenantsRequest { PageSize = 0 }, CancellationToken.None)).Result.Should().BeOfType<BadRequestObjectResult>();
        (await controller.List(new GetPlatformTenantsRequest { PageSize = 20 }, CancellationToken.None)).Result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task RenewCertificate_answers_400_for_a_refused_renewal_and_200_otherwise()
    {
        var renewal = new Mock<ITenantCertificateRenewalService>();
        renewal.Setup(s => s.RenewAsync(It.Is<RenewTenantCertificateRequest>(r => r.TenantId == "bad"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RenewTenantCertificateResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["TenantId"] = "Tenant not found." } });
        renewal.Setup(s => s.RenewAsync(It.Is<RenewTenantCertificateRequest>(r => r.TenantId == "T1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RenewTenantCertificateResponse { IsSuccess = true, TenantId = "T1" });
        var controller = new PlatformAdminTenantsController(Mock.Of<IPlatformTenantService>(), renewal.Object);

        (await controller.RenewCertificate(new RenewTenantCertificateRequest { TenantId = "bad" }, CancellationToken.None)).Result.Should().BeOfType<BadRequestObjectResult>();
        (await controller.RenewCertificate(new RenewTenantCertificateRequest { TenantId = "T1" }, CancellationToken.None)).Result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task Me_reports_the_permission_only_for_a_platform_admin()
    {
        var admin = new Mock<IPlatformAdminAccess>();
        admin.Setup(a => a.Evaluate()).Returns(PlatformAdminAccessOutcome.Allowed);
        admin.Setup(a => a.HasPermissionAsync(PlatformAdminPermissions.ReadTenants, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var allowed = await new PlatformAdminController(admin.Object).Me(CancellationToken.None);
        allowed.IsPlatformAdmin.Should().BeTrue();
        allowed.CanReadTenants.Should().BeTrue();
        allowed.CanRenewCertificates.Should().BeFalse("the renew permission was not granted");

        var customer = new Mock<IPlatformAdminAccess>();
        customer.Setup(a => a.Evaluate()).Returns(PlatformAdminAccessOutcome.TenantNotRoot);

        var denied = await new PlatformAdminController(customer.Object).Me(CancellationToken.None);
        denied.IsPlatformAdmin.Should().BeFalse();
        denied.CanReadTenants.Should().BeFalse();
        denied.CanRenewCertificates.Should().BeFalse();
        customer.Verify(a => a.HasPermissionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}

/// <summary>
/// The policy in the real Api pipeline. The test user is signed in to a non-root tenant, not impersonated, and passes
/// every <c>[ProtectedEndPoint]</c> (see <c>TestUserPassesProtectedEndPoint</c>): so a 403 here is the platform admin
/// policy alone refusing a caller who holds the permission.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PlatformAdminPipelineTests(ApiFactory api)
{
    private const string ListPath = "/api/os/PlatformAdminTenants/List?page=0&pageSize=20";
    private const string MePath = "/api/os/PlatformAdmin/Me";

    [Fact]
    public async Task The_tenant_list_refuses_a_caller_without_a_token()
    {
        using var client = api.CreateTenantClient();
        using var response = await client.GetAsync(ListPath);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_tenant_list_refuses_a_signed_in_caller_who_holds_the_permission_but_is_not_a_platform_admin()
    {
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        using var response = await client.GetAsync(ListPath);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("TenantId");
    }

    [Fact]
    public async Task The_menu_question_answers_false_for_a_signed_in_caller_who_is_not_a_platform_admin()
    {
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        using var response = await client.GetAsync(MePath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("isPlatformAdmin").GetBoolean().Should().BeFalse();
        body.RootElement.GetProperty("canReadTenants").GetBoolean().Should().BeFalse();
        body.RootElement.GetProperty("canRenewCertificates").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Certificate_renewal_refuses_a_signed_in_caller_who_holds_the_permission_but_is_not_a_platform_admin()
    {
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        using var content = new StringContent("{\"tenantId\":\"T1\"}", System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/api/os/PlatformAdminTenants/RenewCertificate", content);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
