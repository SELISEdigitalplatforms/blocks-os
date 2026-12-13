using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Devops.DomainService.Deployment.Models.Request;
using FluentAssertions;
using Moq;
using ReleaseDriver;

namespace Api.Tests.Os.Controllers;

/// <summary>
/// <c>Release/UpdateRepoDomain</c> over HTTP with the body the console's "Custom domain" dialog sends: only the
/// <c>customDeploymentDomains</c> list, no single <c>customDeploymentDomain</c>. ASP.NET Core's model validation runs
/// on the driver's <see cref="RepoDomainUpdateRequest"/> before the action; with SeliseBlocks.ReleaseDriver.OS 4.0.6
/// it treated the single field as required and answered 400 "The CustomDeploymentDomain field is required.", so the
/// driver was never called. 4.0.7 makes it optional.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ReleaseControllerRepoDomainTests : IDisposable
{
    private readonly ApiFactory _api;
    private readonly Mock<IReleaseDriverService> _driver = FakeReleaseDriverRegistration.Driver;

    public ReleaseControllerRepoDomainTests(ApiFactory api)
    {
        _api = api;
        _driver.Reset();
    }

    public void Dispose() => _driver.Reset();

    private HttpClient Client()
    {
        var client = _api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        return client;
    }

    [Theory]
    [InlineData("""["https://a.example.com","https://b.example.com"]""", new[] { "https://a.example.com", "https://b.example.com" })]
    [InlineData("[]", new string[0])]
    public async Task A_body_with_only_the_domain_list_reaches_the_driver(string listJson, string[] expected)
    {
        RepoDomainUpdateRequest? received = null;
        _driver.Setup(d => d.UpdateRepoDomainAsync(It.IsAny<RepoDomainUpdateRequest>()))
            .Callback<RepoDomainUpdateRequest>(r => received = r)
            .ReturnsAsync(new BaseApiResponse { IsSuccess = true, StatusCode = HttpStatusCode.OK });
        using var client = Client();
        var body = $$"""
            {"projectKey":"P1","projectEnv":"dev","repoWithDomains":[{"repoId":"r-1","repoUrl":"https://github.com/o/shop-web","customDeploymentDomains":{{listJson}}}]}
            """;

        using var response = await client.PostAsync("/api/Release/UpdateRepoDomain", new StringContent(body, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        received.Should().NotBeNull();
        var entry = received!.repoWithDomains.Should().ContainSingle().Subject;
        entry.CustomDeploymentDomains.Should().Equal(expected);
        entry.CustomDeploymentDomain.Should().BeNull();
    }
}
