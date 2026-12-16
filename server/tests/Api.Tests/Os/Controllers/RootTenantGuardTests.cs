using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Api.Controllers.Os;
using FluentAssertions;
using Identifier.DomainService.PlatformAdmin.Access;
using Microsoft.AspNetCore.Authorization;
using Moq;
using LogicSecretController = Api.Controllers.Logic.SecretController;

namespace Api.Tests.Os.Controllers;

/// <summary>Both secret controllers carry <see cref="RootTenantGuardAttribute"/> on the class.</summary>
public sealed class RootTenantGuardTests
{
    [Theory]
    [InlineData(typeof(SecretsController))]
    [InlineData(typeof(LogicSecretController))]
    public void The_secret_controller_carries_the_root_tenant_guard_on_the_class(Type controller)
    {
        // At class level, so an action added later is covered without anyone remembering to.
        controller.GetCustomAttribute<RootTenantGuardAttribute>().Should().NotBeNull();
        controller.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<AllowAnonymousAttribute>() is not null)
            .Should().BeEmpty("no action may opt out of the guard");
    }
}

/// <summary>
/// The guard in the real Api pipeline. The test user passes every <c>[ProtectedEndPoint]</c> (as <c>clouduser</c> passes
/// every root permission), so a 403 here is the root tenant guard alone. The test tenant is not root: a test that needs
/// a root caller stands in for the access check (<see cref="TestOverrides"/>).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class RootTenantGuardPipelineTests(ApiFactory api)
{
    private const string GetsPath = "/api/os/Secrets/gets?pageNumber=1&pageSize=20";
    private const string LogicGetAllPath = "/api/logic/Secret/GetAll";

    private HttpClient SignedInClient()
    {
        var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        return client;
    }

    private static IPlatformAdminAccess RootCaller(PlatformAdminAccessOutcome outcome)
    {
        var access = new Mock<IPlatformAdminAccess>();
        access.Setup(a => a.TargetsRootTenant()).Returns(true);
        access.Setup(a => a.Evaluate()).Returns(outcome);
        return access.Object;
    }

    [Fact]
    public async Task A_signed_in_caller_of_a_non_root_tenant_still_reaches_its_secrets()
    {
        using var client = SignedInClient();

        using var gets = await client.GetAsync(GetsPath);
        using var logic = await client.GetAsync(LogicGetAllPath);

        gets.StatusCode.Should().Be(HttpStatusCode.OK);
        logic.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_plain_console_token_on_the_root_tenant_is_refused_on_every_secret_route()
    {
        using var _ = TestOverrides.Use(RootCaller(PlatformAdminAccessOutcome.NotImpersonated));
        using var client = SignedInClient();

        using var gets = await client.GetAsync(GetsPath);
        using var get = await client.GetAsync("/api/os/Secrets/get?secretId=s1");
        using var value = await client.GetAsync("/api/os/Secrets/value?secretId=s1");
        using var valuesBody = new StringContent("{\"secretIds\":[\"s1\"]}", Encoding.UTF8, "application/json");
        using var values = await client.PostAsync("/api/os/Secrets/values", valuesBody);
        using var setBody = new StringContent("{\"name\":\"n\",\"value\":\"v\",\"type\":\"service\"}", Encoding.UTF8, "application/json");
        using var set = await client.PostAsync("/api/os/Secrets/set", setBody);
        using var logic = await client.GetAsync(LogicGetAllPath);

        foreach (var response in new[] { gets, get, value, values, set, logic })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, response.RequestMessage!.RequestUri!.AbsolutePath);
        }
    }

    [Fact]
    public async Task A_root_project_member_impersonated_into_root_gets_in()
    {
        using var _ = TestOverrides.Use(RootCaller(PlatformAdminAccessOutcome.Allowed));
        using var client = SignedInClient();

        using var gets = await client.GetAsync(GetsPath);
        using var logic = await client.GetAsync(LogicGetAllPath);

        gets.StatusCode.Should().Be(HttpStatusCode.OK);
        logic.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
