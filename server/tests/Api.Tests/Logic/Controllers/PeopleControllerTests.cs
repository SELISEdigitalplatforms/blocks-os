using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Composition.Logic;
using FluentAssertions;
using Identifier.DomainService.People;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Logic.Controllers
{
    /// <summary>
    /// The old logic <c>PeopleController</c> case. The controller answers from <see cref="LogicPeopleReader"/> (B1 fix
    /// round, a concrete reader), so it runs over HTTP and compares with the reader's answer.
    /// </summary>
    [Collection(ApiCollection.Name)]
    public class PeopleControllerTests(ApiFactory api)
    {
        [Fact]
        public async Task Gets_ReturnsResponse()
        {
            using var client = api.CreateTenantClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken("user-1"));
            using var response = await client.PostAsJsonAsync("/api/logic/People/Gets", new { page = 0, pageSize = 5, projectGroupId = "group-1" });
            response.StatusCode.Should().Be(HttpStatusCode.OK);

            using var scope = api.Services.CreateScope();
            using var context = new IntegrationContext(api.TenantId, userId: "user-1");
            var reader = await scope.ServiceProvider.GetRequiredService<LogicPeopleReader>()
                .GetsAsync(new GetPeoplesRequest { Page = 0, PageSize = 5, ProjectGroupId = "group-1" });

            JsonNode.DeepEquals(JsonNode.Parse(await response.Content.ReadAsStringAsync()),
                JsonSerializer.SerializeToNode(reader, new JsonSerializerOptions(JsonSerializerDefaults.Web))).Should().BeTrue();
        }
    }
}
