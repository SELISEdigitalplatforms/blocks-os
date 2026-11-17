using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Devops.DomainService.Deployment.Models.Request;
using FluentAssertions;
using Moq;
using ReleaseDriver;

namespace Api.Tests.Logic;

/// <summary>
/// logic's <c>Deployment/*</c> moved from the release driver package the old logic Api used
/// (<c>SeliseBlocks.ReleaseDriver.OS</c> 4.0.0, <c>DeploymentDriver.IDeploymentDriverService</c>) to the one the Api
/// registers once (4.0.5, <see cref="IReleaseDriverService"/>). The fixtures in <c>Logic/Fixtures</c> were recorded from
/// the 4.0.0 dll: its interface's members and its response type, serialized as the old host answered. Each endpoint,
/// called over HTTP, passes its arguments to the same driver member and answers the recorded JSON for the same
/// driver answer.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PackagedParityTests : IDisposable
{
    private readonly ApiFactory _api;
    private readonly Mock<IReleaseDriverService> _driver = FakeReleaseDriverRegistration.Driver;

    public PackagedParityTests(ApiFactory api)
    {
        _api = api;
        _driver.Reset();
    }

    public void Dispose() => _driver.Reset();

    private static JsonNode Fixture(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Logic", "Fixtures", name + ".json")))!;

    private static ReleaseDriver.BaseApiResponse Ok() => new()
    {
        Data = JsonNode.Parse("""{"repos":[{"id":"r-1","name":"shop-web","branch":"main"}],"total":1}"""),
        Message = "ok",
        StatusCode = HttpStatusCode.OK,
        IsSuccess = true,
    };

    private static ReleaseDriver.BaseApiResponse Error() => new()
    {
        Message = "not authorized",
        StatusCode = HttpStatusCode.Unauthorized,
        Error = "unauthorized",
        Reason = "the provider token expired",
        IsSuccess = false,
        Errors = new Dictionary<string, string> { ["token"] = "expired" },
    };

    private HttpClient Client()
    {
        var client = _api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        return client;
    }

    private static async Task ShouldAnswer(HttpResponseMessage response, string fixture)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, "the old controller returned the driver's answer as a 200 body");
        var actual = JsonNode.Parse(await response.Content.ReadAsStringAsync());
        var expected = Fixture(fixture);
        JsonNode.DeepEquals(actual, expected).Should().BeTrue($"{fixture}.json is what the old logic host answered.\nExpected: {expected.ToJsonString()}\nActual:   {actual?.ToJsonString()}");
    }

    [Fact]
    public void The_release_driver_has_every_member_of_the_old_deployment_driver_and_the_same_response_shape()
    {
        var recorded = Fixture("deployment-driver-4.0.0");
        var members = typeof(IReleaseDriverService).GetMethods()
            .Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"))})")
            .ToList();
        members.Should().Contain(recorded["members"]!.AsArray().Select(n => n!.GetValue<string>()));
        typeof(IReleaseDriverService).GetMethods().Should().OnlyContain(m => m.ReturnType == typeof(Task<ReleaseDriver.BaseApiResponse>));

        var properties = typeof(ReleaseDriver.BaseApiResponse).GetProperties().Select(p => $"{p.PropertyType.Name} {p.Name}").Order().ToList();
        properties.Should().Equal(recorded["responseProperties"]!.AsArray().Select(n => n!.GetValue<string>()).Order());
    }

    public static TheoryData<string, string> Gets => new()
    {
        { "/api/logic/Deployment/IsAuthorized", "IsAuthorizeAsync" },
        { "/api/logic/Deployment/AccessToken?code=c0de", "GetAccessTokenAsync" },
        { "/api/logic/Deployment/GetReposList", "GetReposListAsync" },
        { "/api/logic/Deployment/GetUser", "GetUserAsync" },
        { "/api/logic/Deployment/GetRepos?Search=shop&PageNumber=2&PageSize=5", "SearchRepositoriesAsync" },
        { "/api/logic/Deployment/GetBranches?repo=shop-web", "GetBranchesAsync" },
        { "/api/logic/Deployment/GithubBranchExists?repoId=r-1", "GithubBranchExistsAsync" },
        // The old logic host's path, through the legacy rewrite.
        { "/api/Deployment/GetReposList", "GetReposListAsync" },
    };

    private void SetUpAll(ReleaseDriver.BaseApiResponse answer)
    {
        _driver.Setup(d => d.IsAuthorizeAsync()).ReturnsAsync(answer);
        _driver.Setup(d => d.GetAccessTokenAsync("c0de")).ReturnsAsync(answer);
        _driver.Setup(d => d.RemoveAuthorizationAsync()).ReturnsAsync(answer);
        _driver.Setup(d => d.DeleteAuthorizationAsync()).ReturnsAsync(answer);
        _driver.Setup(d => d.GetReposListAsync()).ReturnsAsync(answer);
        _driver.Setup(d => d.GetUserAsync()).ReturnsAsync(answer);
        _driver.Setup(d => d.SearchRepositoriesAsync("shop", 2, 5)).ReturnsAsync(answer);
        _driver.Setup(d => d.GetBranchesAsync("shop-web")).ReturnsAsync(answer);
        _driver.Setup(d => d.GithubBranchExistsAsync("r-1")).ReturnsAsync(answer);
        _driver.Setup(d => d.UpdateRepoDomainAsync(It.Is<RepoDomainUpdateRequest>(r => r.ProjectEnv == "prod"))).ReturnsAsync(answer);
    }

    [Theory]
    [MemberData(nameof(Gets))]
    public async Task Each_GET_passes_its_arguments_to_the_driver_and_answers_as_before(string path, string member)
    {
        foreach (var (answer, fixture) in new[] { (Ok(), "deployment-ok"), (Error(), "deployment-error") })
        {
            _driver.Reset();
            SetUpAll(answer);
            using var client = Client();

            using var response = await client.GetAsync(path);

            await ShouldAnswer(response, fixture);
            _driver.Invocations.Should().ContainSingle().Which.Method.Name.Should().Be(member);
        }
    }

    [Fact]
    public async Task The_POST_and_DELETE_endpoints_answer_as_before()
    {
        SetUpAll(Ok());
        using var client = Client();

        using (var remove = await client.PostAsync("/api/logic/Deployment/RemoveAuthorization", null))
            await ShouldAnswer(remove, "deployment-ok");
        using (var delete = await client.DeleteAsync("/api/logic/Deployment/DeleteAuthorization"))
            await ShouldAnswer(delete, "deployment-ok");
        using (var update = await client.PostAsJsonAsync("/api/logic/Deployment/UpdateRepoDomain", new { projectEnv = "prod", repoWithDomains = Array.Empty<object>() }))
            await ShouldAnswer(update, "deployment-ok");

        _driver.Invocations.Select(i => i.Method.Name).Should().Equal("RemoveAuthorizationAsync", "DeleteAuthorizationAsync", "UpdateRepoDomainAsync");
    }

    [Fact]
    public async Task Deployment_still_needs_a_token()
    {
        using var client = _api.CreateTenantClient();

        using var response = await client.GetAsync("/api/logic/Deployment/GetReposList");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _driver.Invocations.Should().BeEmpty();
    }
}
