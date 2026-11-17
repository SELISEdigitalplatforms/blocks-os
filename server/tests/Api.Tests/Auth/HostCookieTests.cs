using System.Net;
using FluentAssertions;

namespace Api.Tests.Auth;

/// <summary>
/// Review focus: the merged console calls every area with only its host cookie (IAM's access cookie named after the
/// host) and no <c>Referer</c> (the console sends <c>Referrer-Policy: no-referrer</c>). <c>HostAccessCookieBearer</c>
/// runs for all of <c>/api/*</c> (design §7.4), so a same-origin call is authenticated in every area; a cross-origin
/// call with that cookie is not promoted (Genesis then looks for the caller's own cookie). The cookie holds a test
/// token (<see cref="ApiFactory"/>), which stands in for an IAM token once it is an <c>Authorization</c> header.
/// Rows are added as areas fold in (data in Task 12).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HostCookieTests(ApiFactory api)
{
    [Theory]
    [InlineData("/api/os/Project/Gets")]
    [InlineData("/api/Project/Gets")]
    public async Task Same_origin_call_with_only_the_host_cookie_is_authenticated(string path)
    {
        using var client = api.CreateTenantClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"{ApiFactory.TenantHost}={ApiFactory.TestToken()}");

        using var response = await client.SendAsync(request);

        request.Headers.Referrer.Should().BeNull();
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/api/os/Project/Gets")]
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
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"{ApiFactory.TenantHost}={ApiFactory.TestToken()}");
        request.Headers.Add("Origin", ApiFactory.OtherOrigin);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
