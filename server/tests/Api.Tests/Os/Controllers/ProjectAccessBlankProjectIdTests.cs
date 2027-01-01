using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using FluentAssertions;
using FluentAssertions.Execution;
using MongoDB.Bson;

namespace Api.Tests.Os.Controllers;

/// <summary>
/// os#599 (spec of os#656 §6.3): <c>GET ProjectAccess/History</c> and <c>GET ProjectAccess/Features</c> answer an empty
/// or blank <c>projectGroupId</c> exactly like a missing one (400, <c>isSuccess: false</c>,
/// <c>errors.property_missing</c>), through the real Api pipeline with its project check. A valid id keeps today's
/// answers: 200 for the owner, 403 for a member who is not the owner, and the same answer for an unknown id or an
/// invalid query value.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ProjectAccessBlankProjectIdTests(ApiFactory api)
{
    private const string History = "/api/os/ProjectAccess/History";
    private const string Features = "/api/os/ProjectAccess/Features";

    public static TheoryData<string> Endpoints => new() { History, Features };

    private sealed record Project(string GroupId, string Owner, string Member);

    /// <summary>A project with one environment, its owner and a member with full access, all new per test.</summary>
    private async Task<Project> ProjectAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var group = "blank-id-group-" + suffix;
        var tenant = "blank-id-tenant-" + suffix;
        await api.RootDatabase.GetCollection<BsonDocument>("Tenants").InsertOneAsync(new BsonDocument
        {
            { "_id", tenant }, { "TenantId", tenant }, { "TenantGroupId", group }, { "Name", "blank-id" }, { "IsDisabled", true },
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

        return new Project(group, await Row("blank-id-owner-", owner: true), await Row("blank-id-member-", owner: false, "*"));
    }

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(string userId, string path)
    {
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken(userId));
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);
        using var response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task An_empty_or_blank_project_id_gets_the_answer_of_a_missing_one_H9_H10(string endpoint)
    {
        var project = await ProjectAsync();

        var missing = await GetAsync(project.Owner, endpoint);
        var empty = await GetAsync(project.Owner, endpoint + "?projectGroupId=");
        var blank = await GetAsync(project.Owner, endpoint + "?projectGroupId=%20");

        missing.Status.Should().Be(HttpStatusCode.BadRequest, missing.Body);
        var body = JsonNode.Parse(missing.Body)!;
        body["isSuccess"]!.GetValue<bool>().Should().BeFalse();
        body["errors"]!["property_missing"]!.GetValue<string>().Should().Be("ProjectGroupId is required.");

        using (new AssertionScope())
        {
            empty.Should().Be(missing, "an empty id is answered like a missing one");
            blank.Should().Be(missing, "a blank id is answered like a missing one");
        }
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task A_valid_id_answers_the_owner_and_refuses_a_member_as_before_H11_C9(string endpoint)
    {
        var project = await ProjectAsync();

        var asOwner = await GetAsync(project.Owner, $"{endpoint}?projectGroupId={project.GroupId}");
        asOwner.Status.Should().Be(HttpStatusCode.OK, asOwner.Body);
        JsonNode.Parse(asOwner.Body)!["isSuccess"]!.GetValue<bool>().Should().BeTrue();

        var asMember = await GetAsync(project.Member, $"{endpoint}?projectGroupId={project.GroupId}");
        asMember.Status.Should().Be(HttpStatusCode.Forbidden, asMember.Body);
        asMember.Body.Should().Contain("own_project");
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task An_unknown_id_is_answered_as_before_C10(string endpoint)
    {
        var project = await ProjectAsync();

        var unknown = await GetAsync(project.Owner, $"{endpoint}?projectGroupId=unknown-{Guid.NewGuid():N}");

        unknown.Status.Should().Be(HttpStatusCode.Forbidden, unknown.Body);
        unknown.Body.Should().Contain("own_project");
    }

    [Fact]
    public async Task An_invalid_page_of_the_history_is_answered_as_before_C10()
    {
        var project = await ProjectAsync();

        var invalidPage = await GetAsync(project.Owner, $"{History}?projectGroupId={project.GroupId}&page=abc");

        invalidPage.Status.Should().Be(HttpStatusCode.BadRequest, invalidPage.Body);
        var body = JsonNode.Parse(invalidPage.Body)!;
        body["isSuccess"].Should().BeNull("ASP.NET answers an unreadable page in its own format, as before");
        body["errors"]!["Page"].Should().NotBeNull();
    }
}
