using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.ResponseModel;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using Moq;

namespace Api.Tests.Os.Notifications;

/// <summary>
/// The HTTP contract of os <c>Notification/Gets</c> with <c>includeConsoleBuiltIns</c> (#113, H9, C12): the query binds to
/// the request on both paths, the answer keeps its camelCase shape, and an invalid value is the host's standard 400.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class NotificationGetsContractTests(ApiFactory api)
{
    private HttpClient UserClient()
    {
        var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        return client;
    }

    private static Mock<IConfigurationService> Service(List<GetNotificationConfigurationsRequest> received)
    {
        var service = new Mock<IConfigurationService>();
        service.Setup(s => s.GetNotificationConfigurationsAsync(It.IsAny<GetNotificationConfigurationsRequest>()))
            .Callback<GetNotificationConfigurationsRequest>(received.Add)
            .ReturnsAsync(new GetNotificationConfigurationsResponse
            {
                IsSuccess = true,
                TotalCount = 16,
                Configurations = [new NotificationConfiguration { ItemId = "n-1", Name = "schema-import", NotifyMethod = "schema-import", Scope = NotificationScope.Console, IsBuiltIn = true }],
            });
        return service;
    }

    [Theory]
    [InlineData("/api/Notification/Gets?page=0&pageSize=100&includeConsoleBuiltIns=true")]
    [InlineData("/api/os/Notification/Gets?page=0&pageSize=100&includeConsoleBuiltIns=true")]
    [InlineData("/api/os/Notification/Gets?Page=0&PageSize=100&IncludeConsoleBuiltIns=TRUE")]
    public async Task H9_the_flag_binds_and_the_answer_keeps_its_camelCase_shape(string path)
    {
        var received = new List<GetNotificationConfigurationsRequest>();
        using var _ = TestOverrides.Use(Service(received).Object);
        using var client = UserClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var request = received.Should().ContainSingle().Subject;
        request.IncludeConsoleBuiltIns.Should().BeTrue();
        request.Page.Should().Be(0);
        request.PageSize.Should().Be(100);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["isSuccess"]!.GetValue<bool>().Should().BeTrue();
        body["totalCount"]!.GetValue<long>().Should().Be(16);
        body["configurations"]![0]!["notifyMethod"]!.GetValue<string>().Should().Be("schema-import");
    }

    [Theory]
    [InlineData("/api/Notification/Gets?page=0&pageSize=100")]
    [InlineData("/api/os/Notification/Gets?page=0&pageSize=100&includeConsoleBuiltIns=false")]
    public async Task H3_without_the_flag_or_false_it_binds_false(string path)
    {
        var received = new List<GetNotificationConfigurationsRequest>();
        using var _ = TestOverrides.Use(Service(received).Object);
        using var client = UserClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        received.Should().ContainSingle().Which.IncludeConsoleBuiltIns.Should().BeFalse();
    }

    [Theory]
    [InlineData("/api/Notification/Gets?page=0&pageSize=100&includeConsoleBuiltIns=abc")]
    [InlineData("/api/os/Notification/Gets?page=0&pageSize=100&includeConsoleBuiltIns=abc")]
    public async Task C12_an_invalid_flag_is_a_400_and_the_service_is_not_called(string path)
    {
        var received = new List<GetNotificationConfigurationsRequest>();
        using var _ = TestOverrides.Use(Service(received).Object);
        using var client = UserClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["errors"]!.AsObject().Select(e => e.Key).Should().Contain(k => k.Equals("IncludeConsoleBuiltIns", StringComparison.OrdinalIgnoreCase));
        received.Should().BeEmpty();
    }

    [Fact]
    public async Task C11_the_logic_area_path_ignores_the_flag_and_never_reaches_the_os_service()
    {
        var received = new List<GetNotificationConfigurationsRequest>();
        using var _ = TestOverrides.Use(Service(received).Object);
        using var client = UserClient();

        using var response = await client.GetAsync("/api/logic/Notification/Gets?Page=0&PageSize=5&includeConsoleBuiltIns=true");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        received.Should().BeEmpty();
    }
}
