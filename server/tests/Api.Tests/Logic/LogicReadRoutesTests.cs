using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Composition.Logic;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.Services;
using FluentAssertions;
using Identifier.DomainService.ManagedService;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Api.Tests.Logic;

/// <summary>
/// logic's Identifier and notification-configuration reads over HTTP: <c>/api/logic/Project/Get(s)</c>,
/// <c>People/Gets</c>, <c>Service/GetAll</c> and <c>Notification/Gets</c> answer exactly what logic's readers answer
/// (<see cref="LogicProjectReader"/>, <see cref="LogicPeopleReader"/>, <see cref="LogicServiceReader"/>,
/// <see cref="ILogicNotificationReader"/>, whose answers <c>IdentifierParityTests</c> and <c>DedupeParityTests</c> pin
/// to the fixtures recorded from the old logic code), not os's services.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class LogicReadRoutesTests(ApiFactory api) : IAsyncLifetime
{
    private const string UserId = "user-1";
    private const string Group = "read-routes-group";
    private const string Project = "read-routes-project";
    private const string NotificationId = "read-routes-nc";

    // One row per read, so os's and logic's answers differ (see the guards in each test): People/Gets keeps a search term
    // of any length where os ignores one under 3 characters; Notification/Get answers os's Detail shape with push fields.
    public async Task InitializeAsync()
    {
        await DisposeAsync();
        var db = api.RootDatabase;
        await db.GetCollection<BsonDocument>("Tenants").InsertOneAsync(new BsonDocument
        {
            { "_id", Project }, { "TenantId", Project }, { "TenantGroupId", Group }, { "Name", "read routes" },
            { "IsDisabled", false }, { "Environment", "dev" }, { "Applications", new BsonArray() },
        });
        await db.GetCollection<BsonDocument>("ProjectPeoples").InsertManyAsync(
        [
            PeopleRow("read-r1", UserId, true),
            PeopleRow("read-r2", "read-user-bob", false),
        ]);
        await db.GetCollection<BsonDocument>("Users").InsertManyAsync(
        [
            new BsonDocument { { "_id", UserId }, { "ItemId", UserId }, { "Email", "ann@read.test" }, { "FirstName", "Ann" }, { "LastName", "Lee" }, { "Active", true } },
            new BsonDocument { { "_id", "read-user-bob" }, { "ItemId", "read-user-bob" }, { "Email", "bob@read.test" }, { "FirstName", "Bob" }, { "LastName", "Ray" }, { "Active", true } },
        ]);
        await db.GetCollection<BsonDocument>("BlocksManagedServices").InsertOneAsync(new BsonDocument
        {
            { "_id", "read-svc-1" }, { "ItemId", "read-svc-1" }, { "TenantId", api.TenantId }, { "Name", "read-svc" }, { "ServiceId", "read-svc-id" },
            { "ServiceBusConnectionString", "" }, { "Description", "d" },
        });
        await db.GetCollection<BsonDocument>("NotificationConfigurations").InsertOneAsync(new BsonDocument
        {
            { "_id", NotificationId }, { "ItemId", NotificationId }, { "Name", "read-routes-config" },
            { "CreatedDate", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
        });
    }

    public async Task DisposeAsync()
    {
        var db = api.RootDatabase;
        await db.GetCollection<BsonDocument>("Tenants").DeleteManyAsync(new BsonDocument("_id", Project));
        await db.GetCollection<BsonDocument>("ProjectPeoples").DeleteManyAsync(new BsonDocument("_id", new BsonDocument("$in", new BsonArray { "read-r1", "read-r2" })));
        await db.GetCollection<BsonDocument>("Users").DeleteManyAsync(new BsonDocument("_id", new BsonDocument("$in", new BsonArray { UserId, "read-user-bob" })));
        await db.GetCollection<BsonDocument>("BlocksManagedServices").DeleteManyAsync(new BsonDocument("_id", "read-svc-1"));
        await db.GetCollection<BsonDocument>("NotificationConfigurations").DeleteManyAsync(new BsonDocument("_id", NotificationId));
    }

    private static BsonDocument PeopleRow(string id, string user, bool creator) => new()
    {
        { "_id", id }, { "ItemId", id }, { "UserId", user }, { "Email", user + "@read.test" }, { "TenantId", Project },
        { "IsInvitationSent", true }, { "IsInvitationConfirmed", true }, { "IsCreator", creator }, { "AccessPolicies", new BsonArray() },
    };

    private HttpClient Client()
    {
        var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken(UserId));
        return client;
    }

    private async Task<JsonNode?> Direct(Func<IServiceProvider, Task<object?>> read)
    {
        using var scope = api.Services.CreateScope();
        using var context = new IntegrationContext(api.TenantId, userId: UserId);
        var answer = await read(scope.ServiceProvider);
        var options = api.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>().Value.JsonSerializerOptions;
        return JsonSerializer.SerializeToNode(answer, answer?.GetType() ?? typeof(object), options);
    }

    private static async Task ShouldEqual(HttpResponseMessage response, JsonNode? expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var actual = JsonNode.Parse(text);
        JsonNode.DeepEquals(actual, expected).Should().BeTrue($"the route answers the reader's answer.\nReader: {expected?.ToJsonString()}\nRoute:  {actual?.ToJsonString()}");
    }

    [Fact]
    public async Task Project_Get_is_the_logic_readers_answer()
    {
        using var client = Client();
        using var response = await client.GetAsync("/api/logic/Project/Get");

        var expected = await Direct(async sp => await sp.GetRequiredService<LogicProjectReader>().GetAsync());
        await ShouldEqual(response, expected);
        expected!["data"]!["tenantId"]!.GetValue<string>().Should().Be(api.TenantId);
    }

    [Fact]
    public async Task Project_Gets_is_the_logic_readers_answer()
    {
        using var client = Client();
        using var response = await client.GetAsync("/api/logic/Project/Gets?Page=0&PageSize=10");

        await ShouldEqual(response, await Direct(async sp => await sp.GetRequiredService<LogicProjectReader>()
            .GetsAsync(new GetProjectsRequest { Page = 0, PageSize = 10 })));
    }

    [Fact]
    public async Task People_Gets_is_the_logic_readers_answer_and_not_os()
    {
        // A two-character term: logic's reader filters by it, os's ignores terms under 3 characters.
        var request = new GetPeoplesRequest { Page = 0, PageSize = 10, ProjectGroupId = Group, Filter = "bo" };
        using var client = Client();
        using var response = await client.PostAsJsonAsync("/api/logic/People/Gets", new { page = 0, pageSize = 10, projectGroupId = Group, filter = "bo" });

        var logic = await Direct(async sp => await sp.GetRequiredService<LogicPeopleReader>().GetsAsync(request));
        var os = await Direct(async sp => await sp.GetRequiredService<IPeopleService>().GetPeoplesAsync(request));
        logic!["peoples"]!.AsArray().Should().ContainSingle("only Bob matches 'bo'");
        JsonNode.DeepEquals(logic, os).Should().BeFalse("the seed must tell logic's answer from os's");
        await ShouldEqual(response, logic);
    }

    [Fact]
    public async Task Service_GetAll_is_the_logic_readers_answer()
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync("/api/logic/Service/GetAll", new { });

        var expected = await Direct(async sp => await sp.GetRequiredService<LogicServiceReader>()
            .GetAllAsync(new GetAllServiceRequest()));
        // The seeded row is in the answer. os's service reads the same row the same way (the two readers differ only
        // in which database they read, and the test tenant's database is the root), so this route test cannot tell
        // them apart by data; the route is pinned to logic's reader by its controller and this equality.
        expected!["data"]!.AsArray().Should().ContainSingle();
        await ShouldEqual(response, expected);
    }

    [Fact]
    public async Task Notification_Get_is_the_logic_readers_answer_and_not_os()
    {
        using var client = Client();
        using var response = await client.GetAsync("/api/logic/Notification/Get?ItemId=" + NotificationId);

        var logic = await Direct(async sp => await sp.GetRequiredService<ILogicNotificationReader>().GetAsync(NotificationId));
        var os = await Direct(async sp => await sp.GetRequiredService<Configuration.DomainService.Shared.Services.IConfigurationService>()
            .GetNotificationConfigurationAsync(new GetNotificationConfigurationRequest { ItemId = NotificationId }));
        logic!["itemId"]!.GetValue<string>().Should().Be(NotificationId);
        JsonNode.DeepEquals(logic, os).Should().BeFalse("the seed must tell logic's answer from os's");
        await ShouldEqual(response, logic);
    }

    [Fact]
    public async Task Notification_Gets_is_the_logic_readers_answer()
    {
        using var client = Client();
        using var response = await client.GetAsync("/api/logic/Notification/Gets?Page=0&PageSize=5");

        await ShouldEqual(response, await Direct(async sp => await sp.GetRequiredService<ILogicNotificationReader>()
            .GetsAsync(new GetNotificationConfigurationsRequest { Page = 0, PageSize = 5 })));
    }
}
