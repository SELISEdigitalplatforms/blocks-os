using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Composition.Logic;
using Api.Controllers.Logic;
using FluentAssertions;
using Identifier.DomainService.Projects;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Logic.Controllers
{
    /// <summary>
    /// The old logic <c>ProjectController</c> cases. The controller now answers from <see cref="LogicProjectReader"/> (a
    /// concrete reader on the database, not a mockable service: B1 fix round), so each case runs over HTTP against the
    /// Api and compares with the reader's own answer for the same request.
    /// </summary>
    [Collection(ApiCollection.Name)]
    public class ProjectControllerTests(ApiFactory api)
    {
        private async Task<(JsonNode? Route, JsonNode? Reader)> BothAsync(string query, GetProjectsRequest request)
        {
            using var client = api.CreateTenantClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken("user-1"));
            using var response = await client.GetAsync("/api/logic/Project/Gets" + query);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var route = JsonNode.Parse(await response.Content.ReadAsStringAsync());

            using var scope = api.Services.CreateScope();
            using var context = new IntegrationContext(api.TenantId, userId: "user-1");
            var answer = await scope.ServiceProvider.GetRequiredService<LogicProjectReader>().GetsAsync(request);
            return (route, JsonSerializer.SerializeToNode(answer, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }

        [Fact]
        public async Task Gets_ReturnsTheGroupedProjectsFromTheReader()
        {
            var (route, reader) = await BothAsync("", new GetProjectsRequest());

            route!.GetValueKind().Should().Be(JsonValueKind.Array);
            JsonNode.DeepEquals(route, reader).Should().BeTrue();
        }

        [Fact]
        public async Task Gets_PassesTheRequestToTheReaderUnchanged()
        {
            var (route, reader) = await BothAsync("?TenantGroupId=tg-1&Page=0&PageSize=5", new GetProjectsRequest { TenantGroupId = "tg-1", Page = 0, PageSize = 5 });

            JsonNode.DeepEquals(route, reader).Should().BeTrue();
        }

        [Fact]
        public async Task Gets_ReturnsAnEmptyListWhenTheReaderFindsNothing()
        {
            var (route, _) = await BothAsync("?TenantGroupId=no-such-group", new GetProjectsRequest { TenantGroupId = "no-such-group" });

            route!.AsArray().Should().BeEmpty();
        }

        [Fact]
        public async Task Get_ReturnsTheCurrentProjectFromTheReader()
        {
            using var client = api.CreateTenantClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken("user-1"));

            using var response = await client.GetAsync("/api/logic/Project/Get");

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!["tenantId"]!.GetValue<string>().Should().Be(api.TenantId);
        }

        [Fact]
        public void Get_TakesNoArgumentsSoItCannotBeScopedByTheCaller()
        {
            // The endpoint reads the project from the ambient context rather than from the request.
            typeof(ProjectController).GetMethod(nameof(ProjectController.Get))!.GetParameters().Should().BeEmpty();
        }
    }
}
