using System.Net;
using System.Net.Http.Headers;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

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

        // The list document is read when the host has started, in the background; give the first read a moment.
        var list = await GetAsync(SecretList, member);
        for (var attempt = 0; attempt < 20 && (await list.Content.ReadAsStringAsync()).Contains(Refusal); attempt++)
        {
            list.Dispose();
            await Task.Delay(500);
            list = await GetAsync(SecretList, member);
        }

        using var _ = list;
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
/// A small list document for the API host tests: two secret operations and the endpoints they open. The full list of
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
            }
        },
        {
            "endpoints", new BsonDocument
            {
                { "blocks-os::secret::gets", new BsonArray { "secrets::view" } },
                { "blocks-os::secret::get-value", new BsonArray { "secrets::reveal" } },
            }
        },
    };
}
