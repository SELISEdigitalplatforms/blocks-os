using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.ApiVerification;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using MongoDB.Bson;
using MongoDB.Driver;
using Swashbuckle.AspNetCore.Swagger;

namespace Api.Tests.Os.ApiVerification;

/// <summary>
/// The shared check in the running Api (spec §6.1, §6.7): the named endpoints (C8), Swagger unchanged by the names
/// (C9), the opt-in, the rule APIs over HTTP, and a rule applied without a restart (H15, C10, C11, P1).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ApiVerificationHostTests(ApiFactory api)
{
    /// <summary>Spec §6.1: name, method and address of every named blocks-os endpoint.</summary>
    public static readonly (string Name, string Method, string Route)[] Named =
    [
        ("os.secret.get-value", "GET", "api/os/Secrets/value"),
        ("os.secret.get-values", "POST", "api/os/Secrets/values"),
        ("os.secret.set", "POST", "api/os/Secrets/set"),
        ("os.secret.set-many", "POST", "api/os/Secrets/set-many"),
        ("os.secret.update", "POST", "api/os/Secrets/update"),
        ("os.secret.rotate", "POST", "api/os/Secrets/rotate"),
        ("os.secret.delete", "DELETE", "api/os/Secrets/delete"),
        ("os.secret.purge", "DELETE", "api/os/Secrets/purge"),
        ("os.secret.update-access", "POST", "api/os/Secrets/access"),
        ("os.object.share", "POST", "api/data/objects/share-object"),
        ("os.object.share-many", "POST", "api/data/objects/share-objects"),
        ("os.object.grant-access", "POST", "api/data/objects/grant-access"),
        ("os.object.update-access", "POST", "api/data/objects/update-access-policy"),
        ("os.object.revoke-access", "POST", "api/data/objects/revoke-access-policy"),
        ("os.object.delete-from-trash", "POST", "api/data/objects/delete-from-trash"),
        ("os.download.prepare", "POST", "api/data/objects/download-zip/prepare"),
        ("os.directory.delete", "POST", "api/data/directory/delete-directory"),
        ("os.mail.send", "POST", "api/logic/Mail/Send"),
        ("os.mail.send-to-any", "POST", "api/logic/Mail/SendToAny"),
    ];

    /// <summary>The 23 blocks-iam names of the S2 table (blocks-iam `dev` 759d2891).</summary>
    private static readonly string[] IamNames =
    [
        "iam.user.list", "iam.user.create", "iam.user.update", "iam.user.activate", "iam.user.deactivate", "iam.user.import",
        "iam.user.reset-password", "iam.user.update-access", "iam.user.revoke-access", "iam.user.change-roles", "iam.account.update",
        "iam.account.change-password", "iam.session.revoke", "iam.role.update", "iam.role.archive", "iam.permission.create",
        "iam.permission.update", "iam.permission.archive", "iam.organization.create", "iam.organization.update",
        "iam.signup-link.create", "iam.signup-link.revoke", "iam.signup-link.revoke-by-configuration",
    ];

    private const string Prepare = "/api/data/objects/download-zip/prepare";

    private static List<(string Name, string Method, string Route)> NamedEndpoints(IServiceProvider services) =>
        [.. services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Select(e => (Name: e.Metadata.GetMetadata<IRouteNameMetadata>()?.RouteName, Endpoint: e))
            .Where(x => x.Name is not null)
            .Select(x => (x.Name!, x.Endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Single() ?? "ANY",
                x.Endpoint.RoutePattern.RawText!.TrimStart('/')))];

    [Fact]
    public void The_named_endpoints_are_exactly_the_list_each_at_one_address()
    {
        var endpoints = NamedEndpoints(api.Services);

        endpoints.Select(e => (e.Name, e.Method, e.Route.ToUpperInvariant()))
            .Should().BeEquivalentTo(Named.Select(n => (n.Name, n.Method, n.Route.ToUpperInvariant())));
        endpoints.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Should().OnlyContain(g => g.Count() == 1);
    }

    [Fact]
    public void The_names_are_unique_ignoring_case_also_against_the_blocks_iam_names()
    {
        var all = Named.Select(n => n.Name).Concat(IamNames).ToList();

        all.Should().HaveCount(42);
        all.Distinct(StringComparer.OrdinalIgnoreCase).Should().HaveCount(42);
        Named.Should().OnlyContain(n => System.Text.RegularExpressions.Regex.IsMatch(n.Name, "^os\\.[a-z]+\\.[a-z-]+$"));
    }

    [Fact]
    public void The_host_opts_in_with_the_blocks_secrets_captcha_secret_and_an_mfa_check()
    {
        using var scope = api.Services.CreateScope();

        scope.ServiceProvider.GetService<IApiVerificationCaptchaSecret>().Should().BeOfType<ApiVerificationCaptchaSecret>();
        scope.ServiceProvider.GetService<IApiVerificationMfa>().Should().NotBeNull();
        scope.ServiceProvider.GetService<IApiVerificationService>().Should().NotBeNull();
    }

    [Fact]
    public void Swagger_of_every_area_is_the_same_with_the_names_and_without_them()
    {
        var documents = Blocks.Hosting.Routing.Areas.All.Append("v1").ToList();
        var named = documents.ToDictionary(d => d, d => Json(api.Services, d));

        // The same host with the route names removed from every action (and put back afterwards).
        var actions = api.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .Where(a => a.AttributeRouteInfo?.Name is not null)
            .Select(a => (Route: a.AttributeRouteInfo!, a.AttributeRouteInfo!.Name))
            .ToList();
        actions.Should().HaveCount(Named.Length);
        try
        {
            actions.ForEach(a => a.Route.Name = null);
            foreach (var document in documents)
            {
                Json(api.Services, document).Should().Be(named[document], "the {0} document must not change", document);
            }
        }
        finally
        {
            actions.ForEach(a => a.Route.Name = a.Name);
        }

        named.Values.Should().OnlyContain(json => Named.All(n => !json.Contains($"\"{n.Name}\"", StringComparison.Ordinal)),
            "no route name becomes an operation id or any other part of a document");
    }

    private static string Json(IServiceProvider services, string document)
    {
        using var writer = new StringWriter();
        services.GetRequiredService<ISwaggerProvider>().GetSwagger(document).SerializeAsV3(new OpenApiJsonWriter(writer));
        return writer.ToString();
    }

    // ---- the rule APIs over HTTP ----

    private HttpClient UserClient(string userId = "rules-admin")
    {
        var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken(userId));
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);
        return client;
    }

    [Fact]
    public async Task The_rule_apis_answer_with_the_documented_shapes()
    {
        using var client = UserClient();

        using var list = await client.GetAsync("/api/os/api-verification-rules/list");
        var listBody = await list.Content.ReadAsStringAsync();
        list.StatusCode.Should().Be(HttpStatusCode.OK, listBody);
        var json = JsonNode.Parse(listBody)!;
        json["captchaAvailable"]!.GetValue<bool>().Should().BeFalse();
        json["mfaAvailable"]!.GetValue<bool>().Should().BeFalse();
        json["apis"]!.AsArray().Should().NotBeNull();

        using var save = await client.PostAsJsonAsync("/api/os/api-verification-rules/save", new { apiName = "os.nothing.here", requireCaptcha = true });
        save.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await save.Content.ReadAsStringAsync()).Should().Contain("\"code\":\"api_not_found\"").And.Contain("\"isSuccess\":false");

        using var noCheck = await client.PostAsJsonAsync("/api/os/api-verification-rules/save", new { apiName = "os.secret.set" });
        noCheck.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await noCheck.Content.ReadAsStringAsync()).Should().Contain("\"code\":\"check_required\"");

        using var get = await client.GetAsync("/api/os/api-verification-rules/get");
        get.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await get.Content.ReadAsStringAsync()).Should().Contain("\"code\":\"api_name_required\"");

        using var delete = await client.PostAsJsonAsync("/api/os/api-verification-rules/delete", new { apiName = "os.nothing.here" });
        delete.StatusCode.Should().Be(HttpStatusCode.OK);
        (await delete.Content.ReadAsStringAsync()).Should().Contain("\"isSuccess\":true");
    }

    [Fact]
    public async Task The_rule_apis_need_a_signed_in_caller()
    {
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);

        using var response = await client.GetAsync("/api/os/api-verification-rules/list");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- a rule applied to a named blocks-os API ----

    [Fact]
    public async Task A_saved_rule_applies_without_a_restart_and_a_deleted_one_stops_applying()
    {
        var rules = api.RootDatabase.GetCollection<BsonDocument>(ApiVerificationRule.CollectionName);
        await rules.DeleteManyAsync(new BsonDocument("ApiNameKey", "os.download.prepare"));
        using var client = UserClient("rules-caller");

        // No rule: the call answers as before (whatever the storage says), never with a verification refusal.
        var before = await CallAsync(client);
        before.Body.Should().NotContain(ApiVerificationConstants.VerificationRequired);

        await rules.InsertOneAsync(new BsonDocument
        {
            { "_id", Guid.NewGuid().ToString() },
            { "ApiName", "os.download.prepare" },
            { "ApiNameKey", "os.download.prepare" },
            { "Service", "blocks-os-net-react" },
            { "RequireCaptcha", true },
            { "RequireMfa", false },
            { "AllowUserless", false },
            { "AllowBackground", false },
        });
        try
        {
            // Within a minute (rules are cached 30 s): a normal user's call without a captcha answer is refused.
            var refused = await UntilAsync(client, r => r.Status == HttpStatusCode.Forbidden && r.Body.Contains(ApiVerificationConstants.VerificationRequired));
            refused.Body.Should().Contain(ApiVerificationConstants.CaptchaCheck);

            // With an answer but no usable captcha configuration in the environment: verification_unavailable.
            using var request = new HttpRequestMessage(HttpMethod.Post, Prepare) { Content = JsonContent.Create(new { }) };
            request.Headers.Add(ApiVerificationConstants.CaptchaTokenHeader, "token-without-configuration");
            using var unavailable = await client.SendAsync(request);
            unavailable.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            (await unavailable.Content.ReadAsStringAsync()).Should().Contain(ApiVerificationConstants.VerificationUnavailable);
        }
        finally
        {
            await rules.DeleteManyAsync(new BsonDocument("ApiNameKey", "os.download.prepare"));
        }

        var after = await UntilAsync(client, r => !r.Body.Contains(ApiVerificationConstants.VerificationRequired));
        after.Status.Should().Be(before.Status);
    }

    private static async Task<(HttpStatusCode Status, string Body)> CallAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(Prepare, new { });
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<(HttpStatusCode Status, string Body)> UntilAsync(HttpClient client, Func<(HttpStatusCode Status, string Body), bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var result = await CallAsync(client);
            if (done(result) || DateTime.UtcNow > deadline)
            {
                done(result).Should().BeTrue($"the rule change is seen within a minute (last answer {(int)result.Status}: {result.Body})");
                return result;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}
