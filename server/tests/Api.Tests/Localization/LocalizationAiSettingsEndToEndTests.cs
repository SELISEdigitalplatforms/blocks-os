using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Api.Composition;
using Api.Composition.Localization;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Api.Tests.Localization;

/// <summary>
/// Spec #375 §6.3 and §6.4 through the real Api, Genesis authentication and permission policy, and MongoDB: 401 before
/// the flag (C7), 404 with an empty body while the flag is off (C1), then, with the flag turned on in the running
/// configuration, 403 without <c>savesettings</c> (C4), 400 for a model outside the list (C6) and the saved document in the
/// caller's project database (H2, H3). One ordered scenario, because each step builds on the stored state of the last.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class LocalizationAiSettingsEndToEndTests(ApiFactory api)
{
    private const string Base = "/api/localization/Assistant/";
    private const string Allowed = "f33b30ce-87e0-41fd-b88c-4914af0ea383";
    private const string Selection = "Areas:Localization:Ai:ModelSelectionEnabled";
    private const string AllowedFirst = "Areas:Localization:Ai:AllowedModelIds:0";
    private const string DefaultModel = "Areas:Localization:Ai:DefaultModelId";

    private IMongoCollection<BsonDocument> Documents => api.RootDatabase.GetCollection<BsonDocument>("LocalizationAiSettings");

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient client, HttpMethod method, string action, string? token, string? body = null)
    {
        using var request = new HttpRequestMessage(method, Base + action);
        if (token != null)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        if (body != null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request).ConfigureAwait(false);
        return (response.StatusCode, await response.Content.ReadAsStringAsync().ConfigureAwait(false));
    }

    [Fact]
    public async Task The_model_setting_endpoints_through_the_real_Api()
    {
        await Documents.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        var configuration = (Microsoft.Extensions.Configuration.IConfigurationRoot)api.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
        using var client = api.CreateTenantClient();
        var user = ApiFactory.TestToken("ai-user");
        var save = "{\"modelId\":\"" + Allowed + "\"}";

        // C7: no token is refused before the action, flag or not.
        (await SendAsync(client, HttpMethod.Get, "Models", null)).Status.Should().Be(HttpStatusCode.Unauthorized);
        (await SendAsync(client, HttpMethod.Post, "Settings", null, save)).Status.Should().Be(HttpStatusCode.Unauthorized);

        // C1, H9: the shipped default is off; all three are 404 with an empty body, and the runtime token says "false".
        LocalizationRuntimeValues.AiModelSelection(configuration).Should().Be("false");
        foreach (var (method, action, body) in new[] { (HttpMethod.Get, "Models", (string?)null), (HttpMethod.Get, "Settings", null), (HttpMethod.Post, "Settings", save), (HttpMethod.Post, "Settings", null), (HttpMethod.Post, "Settings", "{not json") })
        {
            var response = await SendAsync(client, method, action, user, body);
            response.Status.Should().Be(HttpStatusCode.NotFound, $"{method} {action}");
            response.Body.Should().BeEmpty($"{method} {action}");
        }
        // Without the permission too: the flag comes first (Ex 1).
        (await SendAsync(client, HttpMethod.Post, "Settings", api.IssueJwt("ai-no-permission"), save)).Status.Should().Be(HttpStatusCode.NotFound);
        (await Documents.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);

        var permissions = api.RootDatabase.GetCollection<BsonDocument>("Permissions");
        var grant = new BsonDocument { { "Resource", AssistantSaveSettings }, { "OrganizationId", "default" } };

        configuration[Selection] = "true";
        configuration[AllowedFirst] = Allowed;
        configuration[DefaultModel] = Allowed;
        try
        {
            ApiStartup.ComputedRuntimeTokens["__BLOCKS_LOCALIZATION_AI_MODEL_SELECTION__"](configuration).Should().Be("true");

            // H1: any signed-in user; no catalogue tenant in the test host, so no model is listed.
            var models = await SendAsync(client, HttpMethod.Get, "Models", api.IssueJwt("ai-reader"));
            models.Status.Should().Be(HttpStatusCode.OK, models.Body);

            // H2: nothing saved yet.
            var empty = await SendAsync(client, HttpMethod.Get, "Settings", api.IssueJwt("ai-reader"));
            empty.Status.Should().Be(HttpStatusCode.OK, empty.Body);
            var emptyBody = JsonNode.Parse(empty.Body)!;
            emptyBody["modelId"].Should().BeNull();
            emptyBody["isAllowed"]!.GetValue<bool>().Should().BeTrue();
            emptyBody["defaultModelId"]!.GetValue<string>().Should().Be(Allowed);

            // C4: a signed-in user without the permission (Genesis's real policy) gets 403 and nothing is written.
            var refused = await SendAsync(client, HttpMethod.Post, "Settings", api.IssueJwt("ai-no-permission"), save);
            refused.Status.Should().Be(HttpStatusCode.Forbidden);
            refused.Body.Should().BeEmpty();
            (await SendAsync(client, HttpMethod.Post, "Settings", api.IssueJwt("ai-no-permission"), "{\"modelId\":5}")).Status
                .Should().Be(HttpStatusCode.Forbidden, "a malformed body tells a caller without the permission nothing either");
            (await Documents.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);

            // The resource row the Genesis policy matches a permission claim against (as SPEC9's webhook test).
            await permissions.ReplaceOneAsync(grant, grant, new ReplaceOptions { IsUpsert = true });
            var admin = api.IssueJwt("ai-admin", [AssistantSaveSettings]);

            // C6: a model outside the list, and a missing body.
            var notAllowed = await SendAsync(client, HttpMethod.Post, "Settings", admin, "{\"modelId\":\"m2\"}");
            notAllowed.Status.Should().Be(HttpStatusCode.BadRequest);
            JsonNode.Parse(notAllowed.Body)!["errors"]!["ModelId"]!.GetValue<string>().Should().Be("This model is not allowed.");
            var noBody = await SendAsync(client, HttpMethod.Post, "Settings", admin);
            noBody.Status.Should().Be(HttpStatusCode.BadRequest);
            JsonNode.Parse(noBody.Body)!["errors"]!["Request"]!.GetValue<string>().Should().Be("A request body is required.");
            var malformed = await SendAsync(client, HttpMethod.Post, "Settings", admin, "{not json");
            malformed.Status.Should().Be(HttpStatusCode.BadRequest);
            JsonNode.Parse(malformed.Body)!["errors"]!["Request"]!.GetValue<string>().Should().Be("The request body is not valid JSON.");
            (await Documents.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);

            // H3: an allowed model is saved in the caller's project database; other properties are ignored.
            var saved = await SendAsync(client, HttpMethod.Post, "Settings", admin, "{\"modelId\":\" " + Allowed + " \",\"projectKey\":\"other\"}");
            saved.Status.Should().Be(HttpStatusCode.OK, saved.Body);
            JsonNode.Parse(saved.Body)!.ToJsonString().Should().Be("{\"isSuccess\":true}");
            var document = await Documents.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
            document["_id"].AsString.Should().Be("default");
            document["ModelId"].AsString.Should().Be(Allowed);
            document["IsSystemModel"].AsBoolean.Should().BeTrue();
            document["UpdatedBy"].AsString.Should().Be("ai-admin");

            var read = JsonNode.Parse((await SendAsync(client, HttpMethod.Get, "Settings", api.IssueJwt("ai-reader"))).Body)!;
            read["modelId"]!.GetValue<string>().Should().Be(Allowed);
            read["updatedBy"]!.GetValue<string>().Should().Be("ai-admin");
            read["updatedDate"]!.GetValue<string>().Should().EndWith("Z");

            // H4: null saves "use the default".
            (await SendAsync(client, HttpMethod.Post, "Settings", admin, "{\"modelId\":null}")).Status.Should().Be(HttpStatusCode.OK);
            (await Documents.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync())["ModelId"].IsBsonNull.Should().BeTrue();
        }
        finally
        {
            configuration[Selection] = "false";
            configuration[AllowedFirst] = "";
            configuration[DefaultModel] = "";
            await Documents.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
            await permissions.DeleteManyAsync(grant);
        }
    }

    private const string AssistantSaveSettings = "blocks-localization::assistant::savesettings";
}
