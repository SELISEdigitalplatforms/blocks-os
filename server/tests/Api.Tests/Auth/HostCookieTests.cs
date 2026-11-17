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

    [Fact]
    public async Task Cross_origin_call_with_the_IAM_token_in_the_host_cookie_is_not_promoted()
    {
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest("/api/os/" + AuthorizeOnlyAction, api.IssueJwt());
        request.Headers.Add("Origin", ApiFactory.OtherOrigin);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]
    public async Task Call_the_browser_marks_as_from_another_site_is_not_promoted(string secFetchSite)
    {
        // A no-cors GET from another site (an <img>, a link) has no Origin; Sec-Fetch-Site still says where it came from.
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest("/api/os/" + AuthorizeOnlyAction, api.IssueJwt());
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

    /// <summary>localization: <c>Config/GetWebHookForCurrentTenant</c> is <c>[Authorize]</c> only, so Genesis's JwtBearer decides.</summary>
    private const string LocalizationAction = "/api/localization/Config/GetWebHookForCurrentTenant";

    [Fact]
    public async Task Localization_same_origin_call_with_only_the_host_cookie_is_authenticated_by_Genesis()
    {
        using var client = api.CreateTenantClient();
        var probe = Guid.NewGuid().ToString("N");
        using var request = HostCookieRequest(LocalizationAction, api.IssueJwt());
        request.Headers.Add(ApiFactory.ProbeHeader, probe);

        using var response = await client.SendAsync(request);

        // 204: the tenant has no webhook configured; what matters is that the request got through authentication.
        ((int)response.StatusCode).Should().BeInRange(200, 299, await response.Content.ReadAsStringAsync());
        ApiFactory.AuthenticatedBy.Should().ContainKey(probe).WhoseValue.Should().Be("Bearer");
    }

    [Fact]
    public async Task Localization_cross_origin_call_with_the_host_cookie_is_not_promoted()
    {
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(LocalizationAction, api.IssueJwt());
        request.Headers.Add("Origin", ApiFactory.OtherOrigin);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Localization_call_the_browser_marks_as_cross_site_is_not_promoted()
    {
        using var client = api.CreateTenantClient();
        using var request = HostCookieRequest(LocalizationAction, api.IssueJwt());
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/api/os/Project/Gets")]
    [InlineData("/api/os/" + AuthorizeOnlyAction)]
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
