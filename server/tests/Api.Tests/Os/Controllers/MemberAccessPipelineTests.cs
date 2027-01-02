using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.ResponseModel;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Moq;

namespace Api.Tests.Os.Controllers;

/// <summary>
/// SPEC36 §12, API host: Genesis's member access check in the os Api's real pipeline, in <c>Enforce</c>
/// (<see cref="ApiFactory"/> registers it so, like the root tenant guard), with the small list document of
/// <see cref="MemberAccessTestList"/>. Environment sessions are impersonated test tokens (<see cref="ApiFactory.EnvironmentTestToken"/>) of the test tenant; owner and
/// member rows are written to the root <c>ProjectPeoples</c> per test (test tokens pass <c>[ProtectedEndPoint]</c>, so only the member access check decides), each test with its own people (the check caches
/// a person's access for 30 seconds).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class MemberAccessPipelineTests(ApiFactory api)
{
    private const string Refusal = "Feature_Access_Denied";
    private const string SecretList = "/api/os/Secrets/gets";
    private const string SecretValue = "/api/os/Secrets/value?secretId=s-1";

    private async Task<string> PersonAsync(bool owner, params string[] grants)
    {
        var userId = (owner ? "owner-" : "member-") + Guid.NewGuid().ToString("N")[..12];
        var row = new BsonDocument
        {
            { "_id", Guid.NewGuid().ToString("N") },
            { "UserId", userId },
            { "TenantId", api.TenantId },
            { "IsCreator", owner },
            { "IsInvitationConfirmed", true },
        };
        if (grants.Length > 0)
        {
            row["FeatureGrants"] = new BsonArray(grants);
        }

        await api.RootDatabase.GetCollection<BsonDocument>("ProjectPeoples").InsertOneAsync(row);
        return userId;
    }

    private async Task<HttpResponseMessage> GetAsync(string path, string userId)
    {
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.EnvironmentTestToken(userId));
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);
        return await client.GetAsync(path);
    }

    private static async Task ShouldBeRefused(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        body.Should().Contain(Refusal);
    }

    private static async Task ShouldNotBeRefused(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(Refusal, $"HTTP {(int)response.StatusCode}");
        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized, body);
    }

    [Fact]
    public void The_host_runs_the_check_in_Enforce()
    {
        api.Services.GetRequiredService<MemberAccessSettings>().Mode.Should().Be(MemberAccessMode.Enforce);
    }

    [Fact]
    public async Task An_owner_passes_everywhere()
    {
        var owner = await PersonAsync(owner: true);

        using var list = await GetAsync(SecretList, owner);
        using var value = await GetAsync(SecretValue, owner);

        await ShouldNotBeRefused(list);
        await ShouldNotBeRefused(value);
    }

    [Fact]
    public async Task A_member_with_secrets_view_reads_the_list_and_is_refused_the_value()
    {
        var member = await PersonAsync(owner: false, "secrets::view");

        using var list = await WaitForTheListAsync(SecretList, member);
        using var value = await GetAsync(SecretValue, member);

        await ShouldNotBeRefused(list);
        await ShouldBeRefused(value);
    }

    [Fact]
    public async Task An_endpoint_the_list_leaves_out_is_refused_to_a_limited_member()
    {
        var member = await PersonAsync(owner: false, "secrets::view");

        // GetMyAccess is in the full list as "open"; the small list leaves it out.
        using var response = await GetAsync("/api/os/People/GetMyAccess?projectGroupId=g1", member);

        await ShouldBeRefused(response);
    }

    [Theory]
    [InlineData("/api/Notification/Gets")]
    [InlineData("/api/os/Notification/Gets")]
    public async Task The_bell_of_a_limited_member_gets_only_the_hub_methods_554(string path)
    {
        using var _ = TestOverrides.Use(NotificationConfigurations().Object);
        var member = await PersonAsync(owner: false, "secrets::view");

        using var response = await WaitForTheListAsync(path + "?page=0&pageSize=100&includeConsoleBuiltIns=true", member);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["isSuccess"]!.GetValue<bool>().Should().BeTrue();
        body["totalCount"]!.GetValue<long>().Should().Be(16);
        var rows = body["configurations"]!.AsArray();
        rows.Select(r => r!["notifyMethod"]!.GetValue<string>()).Should().Equal("order-shipped", "schema-import");
        var empty = JsonSerializer.SerializeToNode(new NotificationConfiguration(), JsonSerializerOptions.Web)!.AsObject();
        foreach (var row in rows.Select(r => r!.AsObject()))
        {
            row.Remove("notifyMethod");
            foreach (var (name, value) in row) JsonNode.DeepEquals(value, empty[name]).Should().BeTrue($"{name} is not for this member");
        }
    }

    [Theory]
    [InlineData("notification::view")]
    [InlineData("workflows::view")]
    [InlineData("functions::view")]
    [InlineData("*")]
    [InlineData(null)]
    public async Task A_member_whose_pages_show_the_configurations_and_the_owner_get_all_of_them_554(string? grant)
    {
        using var _ = TestOverrides.Use(NotificationConfigurations().Object);
        var person = grant is null ? await PersonAsync(owner: true) : await PersonAsync(owner: false, grant);

        using var response = await WaitForTheListAsync("/api/os/Notification/Gets?page=0&pageSize=100", person);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var rows = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["configurations"]!.AsArray();
        rows.Select(r => r!["name"]!.GetValue<string>()).Should().Equal("order-shipped", "os-schema-import");
        rows[0]!["description"]!.GetValue<string>().Should().Be("An order left the warehouse.");
    }

    [Theory]
    [InlineData("/api/os/Notification/Get?itemId=n-1")]
    [InlineData("/api/logic/Notification/Gets?Page=0&PageSize=5")]
    public async Task The_configuration_details_stay_closed_to_a_limited_member_554(string path)
    {
        var member = await PersonAsync(owner: false, "secrets::view");

        using var response = await GetAsync(path, member);

        await ShouldBeRefused(response);
    }

    /// <summary>A project's own configuration and a built-in one of the console.</summary>
    private static Mock<IConfigurationService> NotificationConfigurations()
    {
        var service = new Mock<IConfigurationService>();
        service.Setup(s => s.GetNotificationConfigurationsAsync(It.IsAny<GetNotificationConfigurationsRequest>()))
            .ReturnsAsync(new GetNotificationConfigurationsResponse
            {
                IsSuccess = true,
                TotalCount = 16,
                Configurations =
                [
                    new NotificationConfiguration
                    {
                        ItemId = "n-1", Name = "order-shipped", NotifyMethod = "order-shipped", Description = "An order left the warehouse.",
                        NotificationType = NotificationReceiverTypes.FilterSpecificReceiverType, EnablePersistence = true, CreatedBy = "u-1", Tags = ["orders"],
                    },
                    new NotificationConfiguration
                    {
                        ItemId = "n-2", Name = "os-schema-import", NotifyMethod = "schema-import", Scope = NotificationScope.Console, IsBuiltIn = true,
                        SourceService = "blocks-data",
                    },
                ],
            });
        return service;
    }

    /// <summary>The list document is read when the host has started, in the background; give the first read a moment.</summary>
    private async Task<HttpResponseMessage> WaitForTheListAsync(string path, string userId)
    {
        var response = await GetAsync(path, userId);
        for (var attempt = 0; attempt < 20 && (await response.Content.ReadAsStringAsync()).Contains(Refusal, StringComparison.Ordinal); attempt++)
        {
            response.Dispose();
            await Task.Delay(500);
            response = await GetAsync(path, userId);
        }

        return response;
    }

    [Fact]
    public async Task The_mailbox_needs_the_mailbox_action_SPEC38_C17()
    {
        const string Mailbox = "/api/os/Mail/GetMailBoxMails?page=0&pageSize=10";
        var reader = await PersonAsync(owner: false, "email-management::view", "email-management::mailbox");
        var templatesOnly = await PersonAsync(owner: false, "email-management::view");

        using var allowed = await WaitForTheListAsync(Mailbox, reader);
        using var refused = await GetAsync(Mailbox, templatesOnly);

        await ShouldNotBeRefused(allowed);
        await ShouldBeRefused(refused);
    }

    /// <summary>
    /// SPEC38 C2: the access history answers the project's owner only; a member, also one with Full, and a former owner
    /// get the owner check's 403 <c>own_project</c>. A plain console token, so only the owner check decides.
    /// </summary>
    [Fact]
    public async Task The_access_history_answers_the_owner_only_also_not_a_former_owner_SPEC38_C2()
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var group = "history-group-" + suffix;
        var tenant = "history-tenant-" + suffix;
        await api.RootDatabase.GetCollection<BsonDocument>("Tenants").InsertOneAsync(new BsonDocument
        {
            { "_id", tenant }, { "TenantId", tenant }, { "TenantGroupId", group }, { "Name", "history" }, { "IsDisabled", true },
        });
        async Task<string> Row(string prefix, bool owner, params string[] grants)
        {
            var userId = prefix + suffix;
            var row = new BsonDocument
            {
                { "_id", Guid.NewGuid().ToString("N") }, { "UserId", userId }, { "TenantId", tenant },
                { "IsCreator", owner }, { "IsInvitationConfirmed", true },
            };
            if (grants.Length > 0) row["FeatureGrants"] = new BsonArray(grants);
            await api.RootDatabase.GetCollection<BsonDocument>("ProjectPeoples").InsertOneAsync(row);
            return userId;
        }

        var owner = await Row("history-owner-", owner: true);
        var member = await Row("history-member-", owner: false, "*");
        // Demoted by a transfer: a member with full access, no longer the owner (E12).
        var formerOwner = await Row("history-former-", owner: false, "*");

        async Task<HttpResponseMessage> History(string userId, string query)
        {
            using var client = api.CreateTenantClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken(userId));
            client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);
            return await client.GetAsync("/api/os/ProjectAccess/History" + query);
        }

        using var asOwner = await History(owner, $"?projectGroupId={group}&pageSize=500");
        var ownerBody = await asOwner.Content.ReadAsStringAsync();
        asOwner.StatusCode.Should().Be(HttpStatusCode.OK, ownerBody);
        var page = JsonNode.Parse(ownerBody)!;
        page["isSuccess"]!.GetValue<bool>().Should().BeTrue();
        page["totalCount"]!.GetValue<long>().Should().Be(0);
        page["changes"]!.AsArray().Should().BeEmpty();

        foreach (var refusedUser in new[] { member, formerOwner })
        {
            using var refused = await History(refusedUser, $"?projectGroupId={group}");
            var body = await refused.Content.ReadAsStringAsync();
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
            body.Should().Contain("own_project").And.NotContain("\"changes\"");
        }

        using var missing = await History(owner, "");
        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await missing.Content.ReadAsStringAsync()).Should().Contain("property_missing");

        using var unknownChange = await History(owner, $"?projectGroupId={group}&changes=Deleted");
        unknownChange.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await unknownChange.Content.ReadAsStringAsync()).Should().Contain("invalid_filter").And.Contain("Deleted");
    }

    [Theory]
    [InlineData("captcha::view", "GET", false)]
    [InlineData("captcha::view", "POST", true)]
    [InlineData("captcha::view", "DELETE", true)]
    [InlineData("captcha::manage", "GET", true)]
    [InlineData("captcha::manage", "POST", false)]
    [InlineData("captcha::manage", "DELETE", true)]
    [InlineData("captcha::delete", "GET", true)]
    [InlineData("captcha::delete", "POST", true)]
    [InlineData("captcha::delete", "DELETE", false)]
    public async Task Each_recaptcha_v3_endpoint_needs_its_captcha_operation_653_C4(string grant, string method, bool refused)
    {
        var member = await PersonAsync(owner: false, grant);
        var path = method switch { "GET" => "/api/os/captcha-v3/get", "POST" => "/api/os/captcha-v3/save", _ => "/api/os/captcha-v3/delete" };
        var v3 = api.RootDatabase.GetCollection<BsonDocument>("KeyValueStores");
        var before = await v3.CountDocumentsAsync(new BsonDocument("Key", "captcha-v3"));
        try
        {
            using var client = api.CreateTenantClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.EnvironmentTestToken(member));
            client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (method == "POST") request.Content = System.Net.Http.Json.JsonContent.Create(new { captchaKey = "member-site" });
            using var response = await client.SendAsync(request);

            if (refused)
            {
                await ShouldBeRefused(response);
                (await v3.CountDocumentsAsync(new BsonDocument("Key", "captcha-v3"))).Should().Be(before, "a refused call changes nothing");
            }
            else
            {
                await ShouldNotBeRefused(response);
            }
        }
        finally
        {
            await v3.DeleteManyAsync(new BsonDocument("Key", "captcha-v3"));
        }
    }

    [Fact]
    public void The_recaptcha_v3_entries_only_add_to_the_list_653_C17()
    {
        var endpoints = MemberAccessTestList.Document()["endpoints"].AsBsonDocument;

        endpoints.Names.Where(n => n.Contains("captcha-v3", StringComparison.Ordinal)).Should().BeEquivalentTo(
            "GET /api/os/captcha-v3/get", "POST /api/os/captcha-v3/save", "DELETE /api/os/captcha-v3/delete");
        endpoints["blocks-os::secret::gets"].AsBsonArray.Select(v => v.AsString).Should().Equal("secrets::view");
    }

    [Fact]
    public async Task A_person_without_a_row_is_refused()
    {
        using var response = await GetAsync(SecretList, "stranger-" + Guid.NewGuid().ToString("N")[..12]);

        await ShouldBeRefused(response);
    }

    [Fact]
    public async Task A_plain_project_token_is_not_checked()
    {
        // No environment session (not impersonated): the check does not apply, as before.
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken("plain-" + Guid.NewGuid().ToString("N")[..8]));
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);

        using var response = await client.GetAsync(SecretValue);

        await ShouldNotBeRefused(response);
    }
}

/// <summary>
/// A small list document for the API host tests: two secret operations and the endpoints they open, and the bell's list
/// of notification configurations, open on the os path only. The full list of
/// the appendices lives in the database only (SPEC36 D1) and is not copied here.
/// </summary>
public static class MemberAccessTestList
{
    public const string ServiceName = "blocks-os-net-react";

    public static BsonDocument Document() => new()
    {
        { "service", ServiceName },
        {
            "features", new BsonArray
            {
                new BsonDocument
                {
                    { "id", "secrets" },
                    { "label", "Secret" },
                    { "order", 2 },
                    { "operations", new BsonArray { new BsonDocument { { "id", "view" } }, new BsonDocument { { "id", "reveal" } } } },
                },
                new BsonDocument
                {
                    { "id", "captcha" },
                    { "label", "Captcha" },
                    { "order", 3 },
                    { "operations", new BsonArray { new BsonDocument { { "id", "view" } }, new BsonDocument { { "id", "manage" } }, new BsonDocument { { "id", "delete" } } } },
                },
            }
        },
        {
            "endpoints", new BsonDocument
            {
                { "blocks-os::secret::gets", new BsonArray { "secrets::view" } },
                { "blocks-os::secret::get-value", new BsonArray { "secrets::reveal" } },
                // SPEC38 §6.6: the mailbox is its own action.
                { "blocks-os::mailbox::gets", new BsonArray { "email-management::mailbox" } },
                { "blocks-os::notification::gets", new BsonArray { "notification::view", "workflows::view", "functions::view" } },
                { "GET /api/os/Notification/Gets", new BsonArray { "open" } },
                // blocks-os#653 §6.8: the reCAPTCHA v3 settings, route entries of the existing feature captcha.
                { "GET /api/os/captcha-v3/get", new BsonArray { "captcha::view" } },
                { "POST /api/os/captcha-v3/save", new BsonArray { "captcha::manage" } },
                { "DELETE /api/os/captcha-v3/delete", new BsonArray { "captcha::delete" } },
            }
        },
    };
}
