using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Api.Controllers.Os;
using FluentAssertions;
using Identifier.DomainService.PlatformAdmin;
using Identifier.DomainService.PlatformAdmin.Access;
using Identifier.DomainService.PlatformAdmin.Banners;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace Api.Tests.Os.Controllers;

/// <summary>The banner controllers: each service outcome's status code, the guards, and the menu flag.</summary>
public sealed class PlatformBannersControllerTests
{
    public static TheoryData<PlatformBannerOutcome, int> Outcomes() => new()
    {
        { PlatformBannerOutcome.Ok, 200 },
        { PlatformBannerOutcome.Invalid, 400 },
        { PlatformBannerOutcome.NotFound, 404 },
        { PlatformBannerOutcome.Conflict, 409 },
    };

    private static int StatusOf(IActionResult? result) => result.Should().BeAssignableTo<ObjectResult>().Subject.StatusCode ?? 200;

    private static PlatformBannerResponse Banner(PlatformBannerOutcome outcome) =>
        new() { Outcome = outcome, IsSuccess = outcome == PlatformBannerOutcome.Ok };

    private static PlatformBannerCommandResponse Command(PlatformBannerOutcome outcome) =>
        new() { Outcome = outcome, IsSuccess = outcome == PlatformBannerOutcome.Ok };

    [Theory]
    [MemberData(nameof(Outcomes))]
    public async Task Admin_actions_answer_the_status_of_their_outcome(PlatformBannerOutcome outcome, int status)
    {
        var service = new Mock<IPlatformBannerService>();
        service.Setup(s => s.GetAsync("id", It.IsAny<CancellationToken>())).ReturnsAsync(Banner(outcome));
        service.Setup(s => s.SaveAsync(It.IsAny<SavePlatformBannerRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(Banner(outcome));
        service.Setup(s => s.DeleteAsync("id", It.IsAny<CancellationToken>())).ReturnsAsync(Command(outcome));
        service.Setup(s => s.ReorderAsync(It.IsAny<ReorderPlatformBannersRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(Command(outcome));
        var controller = new PlatformAdminBannersController(service.Object);

        StatusOf((await controller.Get("id", CancellationToken.None)).Result).Should().Be(status);
        StatusOf((await controller.Save(new SavePlatformBannerRequest(), CancellationToken.None)).Result).Should().Be(status);
        StatusOf((await controller.Delete("id", CancellationToken.None)).Result).Should().Be(status);
        StatusOf((await controller.Reorder(new ReorderPlatformBannersRequest(), CancellationToken.None)).Result).Should().Be(status);
    }

    [Fact]
    public async Task List_answers_200_with_the_banners()
    {
        var service = new Mock<IPlatformBannerService>();
        service.Setup(s => s.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetPlatformBannersResponse { IsSuccess = true, TotalCount = 1, Banners = [new PlatformBannerListItem { Id = "b1" }] });

        var result = (await new PlatformAdminBannersController(service.Object).List(CancellationToken.None)).Result;

        result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<GetPlatformBannersResponse>().Which.TotalCount.Should().Be(1);
    }

    [Theory]
    [InlineData(PlatformBannerOutcome.Ok, 200)]
    [InlineData(PlatformBannerOutcome.Invalid, 400)]
    public async Task GetActive_answers_200_or_400(PlatformBannerOutcome outcome, int status)
    {
        var active = new Mock<IActivePlatformBannerService>();
        active.Setup(s => s.GetActiveAsync("blocks-os", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetActivePlatformBannersResponse { Outcome = outcome, IsSuccess = outcome == PlatformBannerOutcome.Ok });

        var result = (await new PlatformBannersController(active.Object).GetActive("blocks-os", CancellationToken.None)).Result;

        StatusOf(result).Should().Be(status);
    }

    [Fact]
    public void The_admin_controller_is_a_platform_admin_controller_with_manage_banners_on_every_action()
    {
        // PlatformAdminControllerTests checks every PlatformAdmin* controller generically; this names the permission.
        typeof(PlatformAdminBannersController).GetCustomAttributes<AuthorizeAttribute>()
            .Should().Contain(a => a.Policy == PlatformAdminPolicy.Name);
        var actions = typeof(PlatformAdminBannersController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        actions.Select(a => a.Name).Should().BeEquivalentTo("List", "Get", "Save", "Delete", "Reorder");
        foreach (var action in actions)
        {
            action.GetCustomAttribute<Blocks.Genesis.ProtectedEndPointAttribute>()!.ResourceName
                .Should().Be("blocks-os::platform-admin::manage-banners");
        }
    }

    [Fact]
    public void The_live_banner_read_needs_a_signed_in_caller_and_nothing_else()
    {
        var authorize = typeof(PlatformBannersController).GetCustomAttributes<AuthorizeAttribute>().Should().ContainSingle().Subject;
        authorize.Policy.Should().BeNull();
        typeof(PlatformBannersController).GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        var action = typeof(PlatformBannersController).GetMethod(nameof(PlatformBannersController.GetActive))!;
        action.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        action.GetCustomAttribute<Blocks.Genesis.ProtectedEndPointAttribute>().Should().BeNull();
    }

    [Fact]
    public async Task Me_reports_manage_banners_only_for_a_platform_admin_who_holds_it()
    {
        var bannersOnly = new Mock<IPlatformAdminAccess>();
        bannersOnly.Setup(a => a.Evaluate()).Returns(PlatformAdminAccessOutcome.Allowed);
        bannersOnly.Setup(a => a.HasPermissionAsync(PlatformAdminPermissions.ManageBanners, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var allowed = await new PlatformAdminController(bannersOnly.Object).Me(CancellationToken.None);
        allowed.IsPlatformAdmin.Should().BeTrue();
        allowed.CanManageBanners.Should().BeTrue();
        allowed.CanReadTenants.Should().BeFalse();

        var withoutIt = new Mock<IPlatformAdminAccess>();
        withoutIt.Setup(a => a.Evaluate()).Returns(PlatformAdminAccessOutcome.Allowed);
        withoutIt.Setup(a => a.HasPermissionAsync(PlatformAdminPermissions.ReadTenants, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        (await new PlatformAdminController(withoutIt.Object).Me(CancellationToken.None)).CanManageBanners.Should().BeFalse();

        var customer = new Mock<IPlatformAdminAccess>();
        customer.Setup(a => a.Evaluate()).Returns(PlatformAdminAccessOutcome.NotImpersonated);
        customer.Setup(a => a.HasPermissionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        (await new PlatformAdminController(customer.Object).Me(CancellationToken.None)).CanManageBanners.Should().BeFalse();
        customer.Verify(a => a.HasPermissionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}

/// <summary>
/// The banner endpoints in the real Api pipeline. The test user is signed in to a non-root tenant, not impersonated, and
/// passes every <c>[ProtectedEndPoint]</c>: a 403 on an admin action is the platform admin policy alone.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PlatformBannersPipelineTests(ApiFactory api)
{
    private const string ActivePath = "/api/os/PlatformBanners/GetActive?service=blocks-os";

    private HttpClient SignedIn()
    {
        var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        return client;
    }

    private static HttpRequestMessage[] AdminRequests() =>
    [
        new(HttpMethod.Get, "/api/os/PlatformAdminBanners/List"),
        new(HttpMethod.Get, "/api/os/PlatformAdminBanners/Get?id=b1"),
        new(HttpMethod.Post, "/api/os/PlatformAdminBanners/Save")
        {
            Content = new StringContent("{\"name\":\"n\",\"message\":\"m\",\"type\":\"Info\",\"allApps\":true}", Encoding.UTF8, "application/json"),
        },
        new(HttpMethod.Delete, "/api/os/PlatformAdminBanners/Delete?id=b1"),
        new(HttpMethod.Post, "/api/os/PlatformAdminBanners/Reorder")
        {
            Content = new StringContent("{\"ids\":[\"b1\"]}", Encoding.UTF8, "application/json"),
        },
    ];

    [Fact]
    public async Task Every_admin_action_and_the_live_banners_refuse_a_caller_without_a_token()
    {
        using var client = api.CreateTenantClient();
        foreach (var request in AdminRequests().Append(new HttpRequestMessage(HttpMethod.Get, ActivePath)))
        {
            using (request)
            using (var response = await client.SendAsync(request))
            {
                response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, request.RequestUri!.ToString());
            }
        }
    }

    [Fact]
    public async Task Every_admin_action_refuses_a_signed_in_caller_who_holds_the_permission_but_is_not_a_platform_admin()
    {
        using var client = SignedIn();
        foreach (var request in AdminRequests())
        {
            using (request)
            using (var response = await client.SendAsync(request))
            {
                response.StatusCode.Should().Be(HttpStatusCode.Forbidden, request.RequestUri!.ToString());
            }
        }
    }

    [Fact]
    public async Task Any_signed_in_caller_reads_the_live_banners()
    {
        using var client = SignedIn();
        using var response = await client.GetAsync(ActivePath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("isSuccess").GetBoolean().Should().BeTrue();
        body.RootElement.GetProperty("banners").GetArrayLength().Should().BeLessThanOrEqualTo(3);
    }

    [Theory]
    [InlineData("/api/os/PlatformBanners/GetActive")]
    [InlineData("/api/os/PlatformBanners/GetActive?service=")]
    [InlineData("/api/os/PlatformBanners/GetActive?service=blocks-data")]
    public async Task The_live_banners_refuse_a_missing_or_unknown_service(string path)
    {
        using var client = SignedIn();
        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errors").GetProperty("Service").GetString()
            .Should().Be("Service must be one of: blocks-os, blocks-iam, blocks-agents, blocks-release, blocks-utilities, blocks-studio.");
    }

    [Fact]
    public async Task The_menu_question_says_no_banners_for_a_caller_who_is_not_a_platform_admin()
    {
        using var client = SignedIn();
        using var response = await client.GetAsync("/api/os/PlatformAdmin/Me");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("canManageBanners").GetBoolean().Should().BeFalse();
    }
}
