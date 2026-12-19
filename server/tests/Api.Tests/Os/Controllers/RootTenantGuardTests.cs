using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Api.Controllers.Os;
using FluentAssertions;
using Identifier.DomainService.PlatformAdmin.Access;
using Microsoft.AspNetCore.Authorization;
using Moq;
using LogicMailController = Api.Controllers.Logic.MailController;
using LogicSecretController = Api.Controllers.Logic.SecretController;
using LogicDeploymentController = Api.Controllers.Logic.DeploymentController;
using MonitorController = Api.Controllers.Monitor.MonitorController;

namespace Api.Tests.Os.Controllers;

/// <summary>
/// The secret and mail controllers carry <see cref="RootTenantGuardAttribute"/> on the class; the logic mail reads and the
/// release driver calls on the token tenant's repositories carry it per action.
/// </summary>
public sealed class RootTenantGuardTests
{
    [Theory]
    [InlineData(typeof(SecretsController))]
    [InlineData(typeof(LogicSecretController))]
    [InlineData(typeof(MailController))]
    [InlineData(typeof(MailDefaultsController))]
    [InlineData(typeof(MailConfigurationUsageController))]
    public void The_controller_carries_the_root_tenant_guard_on_the_class(Type controller)
    {
        // At class level, so an action added later is covered without anyone remembering to.
        controller.GetCustomAttribute<RootTenantGuardAttribute>().Should().NotBeNull();
        controller.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<AllowAnonymousAttribute>() is not null)
            .Should().BeEmpty("no action may opt out of the guard");
    }

    [Theory]
    [InlineData(nameof(LogicMailController.GetMailBoxMails))]
    [InlineData(nameof(LogicMailController.GetMailBoxMail))]
    [InlineData(nameof(LogicMailController.Gets))]
    public void The_logic_mail_reads_carry_the_root_tenant_guard(string action)
    {
        // The same mailbox and mail configurations as the os MailController, under /api/logic/Mail.
        typeof(LogicMailController).GetMethod(action)!.GetCustomAttribute<RootTenantGuardAttribute>().Should().NotBeNull();
    }

    [Theory]
    [InlineData(nameof(LogicMailController.Send))]
    [InlineData(nameof(LogicMailController.SendToAny))]
    public void The_logic_mail_sends_are_not_guarded_yet(string action)
    {
        // blocks-agents sends with a tenant admin client credential whose tenant can be root: the guard would refuse
        // those sends. Guarding them is a separate change, made together with agents; this test makes it a conscious one.
        typeof(LogicMailController).GetCustomAttribute<RootTenantGuardAttribute>().Should().BeNull();
        typeof(LogicMailController).GetMethod(action)!.GetCustomAttribute<RootTenantGuardAttribute>().Should().BeNull();
    }
    [Theory]
    [InlineData(typeof(ReleaseController), nameof(ReleaseController.GetReposList))]
    [InlineData(typeof(ReleaseController), nameof(ReleaseController.GithubBranchExists))]
    [InlineData(typeof(ReleaseController), nameof(ReleaseController.UpdateRepoDomain))]
    [InlineData(typeof(LogicDeploymentController), nameof(LogicDeploymentController.GetReposList))]
    [InlineData(typeof(LogicDeploymentController), nameof(LogicDeploymentController.GithubBranchExists))]
    [InlineData(typeof(LogicDeploymentController), nameof(LogicDeploymentController.UpdateRepoDomain))]
    [InlineData(typeof(MonitorController), nameof(MonitorController.GetReposList))]
    public void The_release_driver_calls_on_the_token_tenants_repositories_carry_the_root_tenant_guard(Type controller, string action)
    {
        // The release driver reads and writes the repositories of the token's tenant. A plain console token would reach
        // the root tenant's repositories; the console calls these only from a project's pages, impersonated.
        controller.GetMethod(action)!.GetCustomAttribute<RootTenantGuardAttribute>().Should().NotBeNull();
    }

    [Theory]
    [InlineData(nameof(ReleaseController.IsAuthorized))]
    [InlineData(nameof(ReleaseController.AccessToken))]
    [InlineData(nameof(ReleaseController.RemoveAuthorization))]
    [InlineData(nameof(ReleaseController.GetUser))]
    [InlineData(nameof(ReleaseController.GetRepos))]
    public void The_console_github_connection_calls_are_not_guarded(string action)
    {
        // The console's project-group pages call these with the user's own root sign-in. They act only on the caller's
        // own GitHub connection, so the guard is per action, not on the controller.
        typeof(ReleaseController).GetCustomAttribute<RootTenantGuardAttribute>().Should().BeNull();
        typeof(LogicDeploymentController).GetCustomAttribute<RootTenantGuardAttribute>().Should().BeNull();
        typeof(ReleaseController).GetMethod(action)!.GetCustomAttribute<RootTenantGuardAttribute>().Should().BeNull();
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

    // ---- Mail: configurations, defaults, usage, templates, mailbox ----

    private const string MailGetsPath = "/api/os/Mail/Gets";

    [Fact]
    public async Task A_signed_in_caller_of_a_non_root_tenant_still_reaches_its_mail_configurations()
    {
        using var client = SignedInClient();

        using var response = await client.GetAsync(MailGetsPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        // A write gets past the guard too (an empty body is then refused by validation, not by the guard).
        using var body = new StringContent("{}", Encoding.UTF8, "application/json");
        using var save = await client.PostAsync("/api/os/Mail/SetProjectFallback", body);
        save.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        save.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_plain_console_token_on_the_root_tenant_is_refused_on_every_mail_route()
    {
        using var _ = TestOverrides.Use(RootCaller(PlatformAdminAccessOutcome.NotImpersonated));
        using var client = SignedInClient();

        var reads = new[]
        {
            MailGetsPath,
            "/api/os/Mail/Get?itemId=m1",
            "/api/os/Mail/GetTemplates",
            "/api/os/Mail/GetMailBoxMails",
            "/api/os/Mail/GetConfigurationUsage?itemId=m1",
        };
        foreach (var path in reads)
        {
            using var response = await client.GetAsync(path);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
        }

        var writes = new[]
        {
            "/api/os/Mail/Save",
            "/api/os/Mail/SaveTemplate",
            "/api/os/Mail/SetProjectFallback",
            "/api/os/Mail/SetOrganizationDefaults",
        };
        foreach (var path in writes)
        {
            using var body = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(path, body);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
        }
    }

    [Fact]
    public async Task A_root_project_member_impersonated_into_root_reaches_the_mail_configurations()
    {
        using var _ = TestOverrides.Use(RootCaller(PlatformAdminAccessOutcome.Allowed));
        using var client = SignedInClient();

        using var response = await client.GetAsync(MailGetsPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ---- Logic mail reads: the same mailbox and configurations under /api/logic/Mail ----

    private static readonly string[] LogicMailReads =
    [
        "/api/logic/Mail/Gets",
        "/api/logic/Mail/GetMailBoxMails?PageNumber=1&PageSize=20",
        "/api/logic/Mail/GetMailBoxMail?MessageId=m1",
    ];

    [Fact]
    public async Task A_plain_console_token_on_the_root_tenant_is_refused_on_the_logic_mail_reads()
    {
        using var _ = TestOverrides.Use(RootCaller(PlatformAdminAccessOutcome.NotImpersonated));
        using var client = SignedInClient();

        foreach (var path in LogicMailReads)
        {
            using var response = await client.GetAsync(path);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
        }
    }

    [Fact]
    public async Task The_logic_mail_reads_still_answer_a_non_root_caller_and_a_root_project_member()
    {
        using (var client = SignedInClient())
        {
            foreach (var path in LogicMailReads)
            {
                using var response = await client.GetAsync(path);
                response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden, path);
                response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized, path);
            }
        }

        using var _ = TestOverrides.Use(RootCaller(PlatformAdminAccessOutcome.Allowed));
        using var rootMember = SignedInClient();
        using var gets = await rootMember.GetAsync(LogicMailReads[0]);
        gets.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ---- Release driver calls on the token tenant's repositories ----

    private static readonly string[] ReleaseRepositoryReads =
    [
        "/api/os/Release/GetReposList",
        "/api/os/Release/GithubBranchExists?repoId=r1",
        "/api/logic/Deployment/GetReposList",
        "/api/logic/Deployment/GithubBranchExists?repoId=r1",
        "/api/Monitor/repos-list",
    ];

    private static readonly string[] ReleaseRepositoryWrites =
    [
        "/api/os/Release/UpdateRepoDomain",
        "/api/logic/Deployment/UpdateRepoDomain",
    ];

    [Fact]
    public async Task A_plain_console_token_on_the_root_tenant_is_refused_on_the_release_repository_calls()
    {
        using var _ = TestOverrides.Use(RootCaller(PlatformAdminAccessOutcome.NotImpersonated));
        using var client = SignedInClient();

        foreach (var path in ReleaseRepositoryReads)
        {
            using var response = await client.GetAsync(path);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
        }

        foreach (var path in ReleaseRepositoryWrites)
        {
            using var body = new StringContent("{\"repoId\":\"r1\"}", Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(path, body);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
        }
    }

    [Fact]
    public async Task The_release_repository_calls_still_answer_a_project_caller()
    {
        using var client = SignedInClient();

        foreach (var path in ReleaseRepositoryReads)
        {
            using var response = await client.GetAsync(path);
            response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden, path);
            response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized, path);
            response.StatusCode.Should().NotBe(HttpStatusCode.NotFound, path);
        }
    }

    [Fact]
    public async Task The_console_github_connection_check_still_answers_a_plain_console_token()
    {
        using var _ = TestOverrides.Use(RootCaller(PlatformAdminAccessOutcome.NotImpersonated));
        using var client = SignedInClient();

        using var response = await client.GetAsync("/api/os/Release/IsAuthorized");

        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
    }
}
