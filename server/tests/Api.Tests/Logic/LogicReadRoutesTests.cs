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

namespace Api.Tests.Logic;

/// <summary>
/// logic's Identifier and notification-configuration reads over HTTP: <c>/api/logic/Project/Get(s)</c>,
/// <c>People/Gets</c>, <c>Service/GetAll</c> and <c>Notification/Gets</c> answer exactly what logic's readers answer
/// (<see cref="LogicProjectReader"/>, <see cref="LogicPeopleReader"/>, <see cref="LogicServiceReader"/>,
/// <see cref="ILogicNotificationReader"/>, whose answers <c>IdentifierParityTests</c> and <c>DedupeParityTests</c> pin
/// to the fixtures recorded from the old logic code), not os's services.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class LogicReadRoutesTests(ApiFactory api)
{
    private const string UserId = "user-1";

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
    public async Task People_Gets_is_the_logic_readers_answer()
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync("/api/logic/People/Gets", new { page = 0, pageSize = 10, projectGroupId = "group-1" });

        await ShouldEqual(response, await Direct(async sp => await sp.GetRequiredService<LogicPeopleReader>()
            .GetsAsync(new GetPeoplesRequest { Page = 0, PageSize = 10, ProjectGroupId = "group-1" })));
    }

    [Fact]
    public async Task Service_GetAll_is_the_logic_readers_answer()
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync("/api/logic/Service/GetAll", new { });

        await ShouldEqual(response, await Direct(async sp => await sp.GetRequiredService<LogicServiceReader>()
            .GetAllAsync(new GetAllServiceRequest())));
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
