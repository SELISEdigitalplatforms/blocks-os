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

namespace Api.Tests.Os.Controllers;

/// <summary>The secret and mail controllers carry <see cref="RootTenantGuardAttribute"/> on the class.</summary>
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
}
