using System.Net;
using FluentAssertions;

namespace Api.Tests.Auth;

/// <summary>
/// Review focus: the merged console calls every area with only its host cookie (IAM's access cookie named after the
/// host) and no <c>Referer</c> (the console sends <c>Referrer-Policy: no-referrer</c>). <c>HostAccessCookieBearer</c>
/// runs for all of <c>/api/*</c> (design §7.4), so a same-origin call is authenticated in every area; a cross-origin
/// or cross-site call with that cookie is not promoted (Genesis then looks for the caller's own cookie).
/// <para>
/// The main rows carry an RS256 token signed with the tenant's certificate (<see cref="ApiFactory.IssueJwt"/>) and go
/// through Genesis's real JwtBearer validation; the probe header proves which scheme authenticated the request. The
/// <c>Project/Gets</c> rows use a test token (<see cref="ApiFactory.TestToken"/>) to reach a <c>[ProtectedEndPoint]</c>
/// action without stored grants. Rows are added as areas fold in (data in Task 12).
/// </para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HostCookieTests(ApiFactory api)
{
    private const string AuthorizeOnlyAction = "UserPreference/Get?Key=sidebar-layout";

    // data (Task 12): every data endpoint is [ProtectedEndPoint] (a stored grant is needed), so a real IAM token
    // without grants gets 403, which still proves Genesis's JwtBearer authenticated the host cookie (401 otherwise).
    private const string DataAuthorizeOnlyAction = "/api/data/gateway-options";

    [Theory]
    [InlineData("/api/os/" + AuthorizeOnlyAction)]
    [InlineData("/api/" + AuthorizeOnlyAction)]
    public async Task Same_origin_call_with_only_an_IAM_token_in_the_host_cookie_is_authenticated_by_Genesis(string path)
    {
        using var client = api.CreateTenantClient();
        var probe = Guid.NewGuid().ToString("N");
        using var request = HostCookieRequest(path, api.IssueJwt());
        request.Headers.Add(ApiFactory.ProbeHeader, probe);

        using var response = await client.SendAsync(request);

        request.Headers.Referrer.Should().BeNull();
        request.Headers.Contains("Origin").Should().BeFalse();
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        ApiFactory.AuthenticatedBy.Should().ContainKey(probe)
            .WhoseValue.Should().Be("Bearer", "Genesis's JwtBearer, not the test scheme, authenticated the request");
    }

    [Theory]
    [InlineData("/api/os/" + AuthorizeOnlyAction)]
    [InlineData(DataAuthorizeOnlyAction)]
    public async Task Cross_origin_call_with_the_IAM_token_in_the_host_cookie_is_not_promoted(string path)
    {
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(path, api.IssueJwt());
        request.Headers.Add("Origin", ApiFactory.OtherOrigin);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("cross-site", "/api/os/" + AuthorizeOnlyAction)]
    [InlineData("same-site", "/api/os/" + AuthorizeOnlyAction)]
    [InlineData("cross-site", DataAuthorizeOnlyAction)]
    public async Task Call_the_browser_marks_as_from_another_site_is_not_promoted(string secFetchSite, string path)
    {
        // A no-cors GET from another site (an <img>, a link) has no Origin; Sec-Fetch-Site still says where it came from.
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(path, api.IssueJwt());
        request.Headers.Add("Sec-Fetch-Site", secFetchSite);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/api/os/Project/Gets")]
    [InlineData("/api/Project/Gets")]
    public async Task Same_origin_call_with_only_the_host_cookie_reaches_a_protected_endpoint(string path)
    {
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(path, ApiFactory.TestToken());

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// localization: <c>Config/GetWebHookForCurrentTenant</c> is a <c>[ProtectedEndPoint]</c> (SPEC9 A7), so, as the
    /// monitor rows, the IAM token carries the permission and the tenant holds the matching <c>Permissions</c> row.
    /// </summary>
    private const string LocalizationAction = "/api/localization/Config/GetWebHookForCurrentTenant";
    private const string _localizationSaveWebhook = "blocks-localization::config::savewebhook";

    [Fact]
    public async Task Localization_same_origin_call_with_only_the_host_cookie_is_authenticated_by_Genesis()
    {
        await SeedPermissionAsync(_localizationSaveWebhook);
        using var client = api.CreateTenantClient();
        var probe = Guid.NewGuid().ToString("N");
        using var request = HostCookieRequest(LocalizationAction, api.IssueJwt(permissions: [_localizationSaveWebhook]));
        request.Headers.Add(ApiFactory.ProbeHeader, probe);

        using var response = await client.SendAsync(request);

        // 200 or 204 (no webhook configured): what matters is that the request got through authentication.
        ((int)response.StatusCode).Should().BeInRange(200, 299, await response.Content.ReadAsStringAsync());
        ApiFactory.AuthenticatedBy.Should().ContainKey(probe).WhoseValue.Should().Be("Bearer");
    }

    [Fact]
    public async Task Localization_same_origin_call_without_the_save_webhook_permission_is_forbidden()
    {
        await SeedPermissionAsync(_localizationSaveWebhook);
        using var client = api.CreateTenantClient();
        var probe = Guid.NewGuid().ToString("N");
        using var request = HostCookieRequest(LocalizationAction, api.IssueJwt());
        request.Headers.Add(ApiFactory.ProbeHeader, probe);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "authenticated, but without the save-webhook permission");
        ApiFactory.AuthenticatedBy.Should().ContainKey(probe).WhoseValue.Should().Be("Bearer");
    }

    [Fact]
    public async Task Localization_cross_origin_call_with_the_host_cookie_is_not_promoted()
    {
        await SeedPermissionAsync(_localizationSaveWebhook);
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(LocalizationAction, api.IssueJwt(permissions: [_localizationSaveWebhook]));
        request.Headers.Add("Origin", ApiFactory.OtherOrigin);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Localization_call_the_browser_marks_as_cross_site_is_not_promoted()
    {
        await SeedPermissionAsync(_localizationSaveWebhook);
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(LocalizationAction, api.IssueJwt(permissions: [_localizationSaveWebhook]));
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/api/os/Project/Gets")]
    [InlineData("/api/os/" + AuthorizeOnlyAction)]
    [InlineData(DataAuthorizeOnlyAction)]
    public async Task Same_origin_call_without_the_cookie_is_refused(string path)
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/api/os/Project/Gets")]
    public async Task Cross_origin_call_with_the_host_cookie_is_not_promoted(string path)
    {
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(path, ApiFactory.TestToken());
        request.Headers.Add("Origin", ApiFactory.OtherOrigin);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Data_same_origin_call_with_only_the_host_cookie_reaches_a_protected_endpoint()
    {
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(DataAuthorizeOnlyAction, ApiFactory.TestToken());

        using var response = await client.SendAsync(request);

        // The action ran (the tenant has no gateway configuration, so its own answer is a 404), which means neither 401 nor 403.
        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized).And.NotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Data_same_origin_call_with_only_the_IAM_token_in_the_host_cookie_is_authenticated_by_Genesis()
    {
        using var client = api.CreateTenantClient();
        var probe = Guid.NewGuid().ToString("N");
        using var request = HostCookieRequest(DataAuthorizeOnlyAction, api.IssueJwt());
        request.Headers.Add(ApiFactory.ProbeHeader, probe);

        using var response = await client.SendAsync(request);

        request.Headers.Referrer.Should().BeNull();
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "authenticated, but the user has no stored grant");
        ApiFactory.AuthenticatedBy.Should().ContainKey(probe).WhoseValue.Should().Be("Bearer");
    }

    /// <summary>
    /// The monitor area: every endpoint is a <c>[ProtectedEndPoint]</c>, so the IAM token carries the permission and
    /// the tenant holds the matching <c>Permissions</c> row; Genesis's JwtBearer and its access check both run.
    /// </summary>
    [Fact]
    public async Task Monitor_same_origin_call_with_only_the_host_cookie_is_authenticated_by_Genesis()
    {
        await SeedMonitorReadPermissionAsync();
        using var client = api.CreateTenantClient();
        var probe = Guid.NewGuid().ToString("N");
        using var request = HostCookieRequest(MonitorReadPath, api.IssueJwt(permissions: [MonitorRead]));
        request.Headers.Add(ApiFactory.ProbeHeader, probe);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        ApiFactory.AuthenticatedBy.Should().ContainKey(probe).WhoseValue.Should().Be("Bearer");
    }

    [Fact]
    public async Task Monitor_cross_origin_call_with_the_host_cookie_is_not_promoted()
    {
        await SeedMonitorReadPermissionAsync();
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(MonitorReadPath, api.IssueJwt(permissions: [MonitorRead]));
        request.Headers.Add("Origin", ApiFactory.OtherOrigin);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Monitor_call_the_browser_marks_as_cross_site_is_not_promoted()
    {
        await SeedMonitorReadPermissionAsync();
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(MonitorReadPath, api.IssueJwt(permissions: [MonitorRead]));
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// The logic area, as the monitor rows: a <c>[ProtectedEndPoint]</c> read, reached with only the host cookie (the
    /// console sends no Referer), authenticated by Genesis's JwtBearer and its access check.
    /// </summary>
    [Fact]
    public async Task Logic_same_origin_call_with_only_the_host_cookie_is_authenticated_by_Genesis()
    {
        await SeedPermissionAsync(LogicRead);
        using var client = api.CreateTenantClient();
        var probe = Guid.NewGuid().ToString("N");
        using var request = HostCookieRequest(LogicReadPath, api.IssueJwt(permissions: [LogicRead]));
        request.Headers.Add(ApiFactory.ProbeHeader, probe);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        ApiFactory.AuthenticatedBy.Should().ContainKey(probe).WhoseValue.Should().Be("Bearer");
    }

    [Fact]
    public async Task Logic_cross_origin_call_with_the_host_cookie_is_not_promoted()
    {
        await SeedPermissionAsync(LogicRead);
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(LogicReadPath, api.IssueJwt(permissions: [LogicRead]));
        request.Headers.Add("Origin", ApiFactory.OtherOrigin);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logic_call_the_browser_marks_as_cross_site_is_not_promoted()
    {
        await SeedPermissionAsync(LogicRead);
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(LogicReadPath, api.IssueJwt(permissions: [LogicRead]));
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private const string LogicRead = "blocks-logic::template::read";
    private const string LogicReadPath = "/api/logic/Template/Gets";

    private async Task SeedPermissionAsync(string resource)
    {
        var permissions = api.RootDatabase.GetCollection<MongoDB.Bson.BsonDocument>("Permissions");
        var row = new MongoDB.Bson.BsonDocument { { "Resource", resource }, { "OrganizationId", "default" } };
        await permissions.ReplaceOneAsync(row, row, new MongoDB.Driver.ReplaceOptions { IsUpsert = true });
    }

    private const string MonitorRead = "blocks-monitor::monitor::read";
    private const string MonitorReadPath = "/api/monitor/Monitor/GetMonitorList?projectKey=host-cookie-tests";

    private async Task SeedMonitorReadPermissionAsync()
    {
        var permissions = api.RootDatabase.GetCollection<MongoDB.Bson.BsonDocument>("Permissions");
        var row = new MongoDB.Bson.BsonDocument { { "Resource", MonitorRead }, { "OrganizationId", "default" } };
        await permissions.ReplaceOneAsync(row, row, new MongoDB.Driver.ReplaceOptions { IsUpsert = true });
    }

    private static HttpRequestMessage HostCookieRequest(string path, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"{ApiFactory.TenantHost}={token}");
        return request;
    }
}
