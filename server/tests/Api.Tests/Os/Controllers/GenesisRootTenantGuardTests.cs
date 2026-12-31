using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using Api.Controllers.Os;
using Billing.Core.Catalog;
using BillingDriver;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Api.Tests.Os.Controllers;

/// <summary>
/// Genesis's root tenant guard (Genesis.OS 4.7.2) in the os Api's real pipeline: a plain token of the root tenant is
/// refused on an endpoint that is neither marked <see cref="RootConsoleApiAttribute"/> nor guarded by the os
/// <c>[RootTenantGuard]</c>. <see cref="ApiFactory"/> runs the guard in Enforce (deployments default to Audit) and lets a
/// test make the test tenant the root tenant through the tenant lookup.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class GenesisRootTenantGuardTests(ApiFactory api)
{
    // A protected endpoint with no [RootConsoleApi] and no os [RootTenantGuard].
    private const string UnmarkedPath = "/api/logic/Notification/Gets";
    private const string AnonymousPath = "/api/os/Version";
    private const string GuardRefusal = "Root_Tenant_Token_Not_Allowed";

    // As a real call: the tenant's own key with its own token (without the key Genesis would read the call as
    // a root token acting on another tenant, which its onboarding allow-list answers before this guard).
    private HttpClient SignedInClient()
    {
        var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);
        return client;
    }

    private IDisposable TestTenantIsRoot()
    {
        var real = ((ForwardingProxy<ITenants>)(object)api.Services.GetRequiredService<ITenants>()).Inner;
        return TestOverrides.Use<ITenants>(new RootTestTenant(real, api.TenantId));
    }

    [Fact]
    public async Task A_plain_root_token_is_refused_by_genesis_on_an_unmarked_endpoint()
    {
        using var _ = TestTenantIsRoot();
        using var client = SignedInClient();

        using var response = await client.GetAsync(UnmarkedPath);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain(GuardRefusal);
    }

    [Fact]
    public async Task The_same_endpoint_is_not_touched_on_a_non_root_tenant()
    {
        using var client = SignedInClient();

        using var response = await client.GetAsync(UnmarkedPath);

        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(GuardRefusal);
    }

    [Theory]
    [InlineData("/api/os/People/GetMyAccess")]
    [InlineData("/api/logic/Notifier/GetNotifications")]
    [InlineData("/api/os/PlatformBanners/GetActive")]
    public async Task A_console_endpoint_marked_RootConsoleApi_takes_a_plain_root_token(string path)
    {
        using var _ = TestTenantIsRoot();
        using var client = SignedInClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(GuardRefusal);
    }

    [Fact]
    public async Task The_billing_page_lists_the_plans_with_a_plain_root_token()
    {
        var plans = new Mock<IBillingPlans>();
        plans.Setup(p => p.ListAsync(It.IsAny<BillingCallContext>(), It.IsAny<CatalogListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BillingDriverResponse<BillingList<BillingPlan>>
            {
                IsSuccess = true,
                StatusCode = HttpStatusCode.OK,
                Data = new BillingList<BillingPlan>([new BillingPlan(new Plan { Code = "free" }, true)], null),
            });
        var catalog = new Mock<IBillingCatalog>();
        catalog.SetupGet(c => c.Plans).Returns(plans.Object);
        FakeBillingDriverRegistration.Driver.SetupGet(b => b.Catalog).Returns(catalog.Object);
        using var _ = TestTenantIsRoot();
        using var client = SignedInClient();

        using var response = await client.GetAsync("/api/os/Billing/Plans");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("free");
    }

    [Theory]
    // Answers for the token's tenant: with a plain root token, the root tenant's own project record.
    [InlineData("/api/os/Project/Get")]
    // The token tenant's notification configurations: with a plain root token, the root tenant's.
    // (Release/GetReposList was the example here; it now carries the os [RootTenantGuard] as well.)
    [InlineData("/api/logic/Notification/Gets")]
    public async Task An_endpoint_that_answers_for_the_token_tenant_is_not_marked_and_refuses_a_plain_root_token(string path)
    {
        using var _ = TestTenantIsRoot();
        using var client = SignedInClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain(GuardRefusal);
    }

    /// <summary>
    /// The endpoints the console calls with the plain root token (its own sign-in, outside a project), and only
    /// those. Each one answers for the caller (its projects, grants, notifications, GitHub link, connect request) or
    /// for the project named in the request under <c>[ProjectPolicy]</c>, or is public. Adding one is a decision:
    /// an endpoint that answers for the token's tenant would hand the root tenant's data to every console user.
    /// </summary>
    [Fact]
    public void Exactly_the_console_endpoints_carry_RootConsoleApi()
    {
        var controllers = typeof(ProjectController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .ToArray();

        controllers.Where(t => t.IsDefined(typeof(RootConsoleApiAttribute), inherit: true))
            .Should().BeEmpty("a controller is marked action by action, so a new action is not marked by accident");

        var marked = controllers
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.IsDefined(typeof(RootConsoleApiAttribute), inherit: true))
                .Select(m => $"{t.Namespace![(t.Namespace!.LastIndexOf('.') + 1)..]}/{t.Name.Replace("Controller", string.Empty, StringComparison.Ordinal)}/{m.Name}"))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        marked.Should().Equal(new[]
        {
            "Localization/Key/GetUilmFile",
            "Localization/Language/Gets",
            "Logic/Notifier/GetNotifications",
            "Logic/Notifier/MarkAllNotificationAsRead",
            "Logic/Notifier/MarkNotificationAsRead",
            "Logic/Storage/CompleteUpload",
            "Logic/Storage/GetFile",
            "Logic/Storage/GetPreSignedUrlForUpload",
            "Os/Billing/ChangePlanAsync",
            "Os/Billing/PlanPreviewsAsync",
            "Os/Billing/PlansAsync",
            "Os/Billing/ProjectInvoicesAsync",
            "Os/Billing/ProjectSubscriptionAsync",
            "Os/Billing/ProjectUsageAsync",
            "Os/Integration/Cancel",
            "Os/Integration/GetRequest",
            "Os/Migration/GetMigrations",
            "Os/Migration/GetMigrationStatus",
            "Os/Migration/Migrate",
            "Os/Migration/Review",
            "Os/Migration/Verify",
            "Os/Notification/Gets",
            "Os/People/GetMyAccess",
            "Os/People/Gets",
            "Os/People/Invite",
            "Os/People/RemoveAccess",
            "Os/People/ResendInvitation",
            "Os/People/SaveAccessPolicy",
            "Os/People/TransferOwnerShip",
            "Os/PlatformBanners/GetActive",
            "Os/Project/AddAsset",
            "Os/Project/Create",
            "Os/Project/DeleteAsset",
            "Os/Project/GetAsset",
            "Os/Project/GetProjectStatus",
            "Os/Project/Gets",
            "Os/Project/Restore",
            "Os/Project/UpdateProjectGroup",
            "Os/ProjectAccess/Features",
            "Os/ProjectAccess/History",
            "Os/ProjectAccess/Save",
            "Os/Release/AccessToken",
            "Os/Release/GetRepos",
            "Os/Release/GetUser",
            "Os/Release/IsAuthorized",
            "Os/Release/RemoveAuthorization",
        }.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void The_notification_hub_is_marked_RootConsoleApi()
    {
        var hub = api.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints)
            .Where(e => e.DisplayName?.Contains("notificationHub", StringComparison.Ordinal) == true)
            .ToArray();

        hub.Should().NotBeEmpty();
        hub.Should().OnlyContain(e => e.Metadata.GetMetadata<RootConsoleApiAttribute>() != null);
    }

    [Fact]
    public async Task An_anonymous_endpoint_stays_open_on_the_root_tenant()
    {
        using var _ = TestTenantIsRoot();
        using var client = SignedInClient();

        using var response = await client.GetAsync(AnonymousPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>The real tenant lookup, with the test tenant flagged as the root tenant (a copy; the cache is untouched).</summary>
    private sealed class RootTestTenant(ITenants inner, string rootTenantId) : ITenants
    {
        private static readonly MethodInfo Clone =
            typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

        public Tenant? GetTenantByID(string tenantId)
        {
            var tenant = inner.GetTenantByID(tenantId);
            if (tenant is null || !string.Equals(tenantId, rootTenantId, StringComparison.Ordinal))
            {
                return tenant;
            }

            var root = (Tenant)Clone.Invoke(tenant, null)!;
            root.IsRootTenant = true;
            return root;
        }

        public Tenant? GetTenantByApplicationDomain(string appName) => inner.GetTenantByApplicationDomain(appName);

        public Dictionary<string, (string, string)> GetTenantDatabaseConnectionStrings() =>
            inner.GetTenantDatabaseConnectionStrings();

        public (string?, string?) GetTenantDatabaseConnectionString(string tenantId) =>
            inner.GetTenantDatabaseConnectionString(tenantId);

        public JwtTokenParameters? GetTenantTokenValidationParameter(string tenantId) =>
            inner.GetTenantTokenValidationParameter(tenantId);

        public Task UpdateTenantVersionAsync(TenantCacheUpdateMessage cacheUpdate) =>
            inner.UpdateTenantVersionAsync(cacheUpdate);
    }
}
