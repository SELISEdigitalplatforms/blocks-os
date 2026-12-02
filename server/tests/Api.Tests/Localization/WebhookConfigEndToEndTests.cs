using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Api.Tests.Localization;

/// <summary>
/// SPEC9 §10 A through the real Api and MongoDB: the webhook secret is write-only, the GETs need the save-webhook
/// permission, and saves always update the tenant's one effective row. One ordered scenario, because each step builds
/// on the stored state the previous one left.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class WebhookConfigEndToEndTests(ApiFactory api)
{
    private const string _permission = "blocks-localization::config::savewebhook";
    private const string _secret = "fake-secret-123";
    private const string _base = "/api/localization/Config/";
    private static readonly string[] _gets = ["GetWebHookForCurrentTenant", "GetCloudWebHook", "GetWebHook"];

    private IMongoCollection<BsonDocument> Rows => api.RootDatabase.GetCollection<BsonDocument>("BlocksWebhooks");

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient client, HttpMethod method, string action, string? token, string? body = null)
    {
        using var request = new HttpRequestMessage(method, _base + action);
        if (token != null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        if (body != null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request).ConfigureAwait(false);
        return (response.StatusCode, await response.Content.ReadAsStringAsync().ConfigureAwait(false));
    }

    private static string SaveBody(string url, string? secret, string? itemId = null) => new JsonObject
    {
        ["itemId"] = itemId,
        ["projectKey"] = "p1",
        ["url"] = url,
        ["contentType"] = "application/json",
        ["blocksWebhookSecret"] = new JsonObject { ["headerKey"] = "X-Hook-Secret", ["secret"] = secret },
        ["isDisabled"] = false,
        ["createDate"] = "2001-01-01T00:00:00Z",
    }.ToJsonString();

    [Fact]
    public async Task Webhook_config_round_trip_masks_the_secret_and_keeps_one_row()
    {
        await Rows.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        var permissions = api.RootDatabase.GetCollection<BsonDocument>("Permissions");
        var grant = new BsonDocument { { "Resource", _permission }, { "OrganizationId", "default" } };
        await permissions.ReplaceOneAsync(grant, grant, new ReplaceOptions { IsUpsert = true });

        using var client = api.CreateTenantClient();
        var admin = ApiFactory.TestToken("webhook-admin");

        // 1. Empty tenant: 204 (C1).
        (await SendAsync(client, HttpMethod.Get, _gets[0], admin)).Status.Should().Be(HttpStatusCode.NoContent);

        // 2. First save with only the mask: refused, nothing written (C2).
        var refused = await SendAsync(client, HttpMethod.Post, "SaveWebHook", admin, SaveBody("https://hooks.example.com/l10n", "********"));
        refused.Status.Should().Be(HttpStatusCode.OK);
        JsonNode.Parse(refused.Body)!["errorMessage"]!.GetValue<string>().Should().Be("Webhook secret is required.");
        (await Rows.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);

        // 3. First real save: one row, server UTC dates, the request's createDate ignored (H9).
        var before = DateTime.UtcNow.AddSeconds(-1);
        var saved = await SendAsync(client, HttpMethod.Post, "SaveWebHook", admin, SaveBody("https://hooks.example.com/l10n", _secret));
        JsonNode.Parse(saved.Body)!["success"]!.GetValue<bool>().Should().BeTrue(saved.Body);
        var row = await Rows.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
        row["CreateDate"].ToUniversalTime().Should().BeAfter(before);
        var itemId = row["_id"].AsString;
        var created = row["CreateDate"].ToUniversalTime();

        // 4. The three GETs: masked, the same fields, never the secret (H1–H4, H14).
        JsonNode? body = null;
        foreach (var get in _gets)
        {
            var (status, text) = await SendAsync(client, HttpMethod.Get, get, admin);
            status.Should().Be(HttpStatusCode.OK, get);
            text.Should().Contain("\"secret\":\"********\"").And.Contain("\"hasSecret\":true").And.NotContain(_secret);
            var node = JsonNode.Parse(text)!;
            node["itemId"]!.GetValue<string>().Should().Be(itemId);
            node["url"]!.GetValue<string>().Should().Be("https://hooks.example.com/l10n");
            node["blocksWebhookSecret"]!["headerKey"]!.GetValue<string>().Should().Be("X-Hook-Secret");
            body ??= node;
        }

        // 5. Post the GET body back with only the URL changed and no itemId: same row, secret kept (H5, H8, H10).
        var edited = body!.AsObject();
        edited.Remove("itemId");
        edited["url"] = "https://hooks.example.com/v2";
        var kept = await SendAsync(client, HttpMethod.Post, "SaveWebHook", admin, edited.ToJsonString());
        JsonNode.Parse(kept.Body)!["success"]!.GetValue<bool>().Should().BeTrue(kept.Body);
        row = await Rows.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
        row["_id"].AsString.Should().Be(itemId);
        row["Url"].AsString.Should().Be("https://hooks.example.com/v2");
        row["BlocksWebhookSecret"]["Secret"].AsString.Should().Be(_secret);
        row["CreateDate"].ToUniversalTime().Should().Be(created);
        row["LastUpdateDate"].ToUniversalTime().Should().BeAfter(created);

        // 6. A legacy second row: reads and saves keep using the first one (C4, C5).
        await Rows.InsertOneAsync(new BsonDocument
        {
            { "_id", "legacy-second" },
            { "CreateDate", created.AddDays(1) },
            { "LastUpdateDate", created.AddDays(1) },
            { "Url", "https://b.example.com" },
            { "ContentType", "application/json" },
            { "BlocksWebhookSecret", new BsonDocument { { "Secret", "fake-secret-b" }, { "HeaderKey", "X-B" } } },
            { "IsDisabled", false },
        });
        var current = JsonNode.Parse((await SendAsync(client, HttpMethod.Get, _gets[0], admin)).Body)!;
        current["itemId"]!.GetValue<string>().Should().Be(itemId);
        await SendAsync(client, HttpMethod.Post, "SaveWebHook", admin, SaveBody("https://hooks.example.com/v3", "********", itemId: "legacy-second"));
        var rows = (await Rows.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync()).ToDictionary(r => r["_id"].AsString);
        rows.Should().HaveCount(2);
        rows[itemId]["Url"].AsString.Should().Be("https://hooks.example.com/v3");
        rows["legacy-second"]["Url"].AsString.Should().Be("https://b.example.com");

        // 7. A signed-in user without the permission cannot save (C11) ...
        var noGrant = api.IssueJwt("webhook-reader");
        var forbiddenSave = await SendAsync(client, HttpMethod.Post, "SaveWebHook", noGrant, SaveBody("https://evil.example.com", "x"));
        forbiddenSave.Status.Should().Be(HttpStatusCode.Forbidden);
        (await Rows.Find(Builders<BsonDocument>.Filter.Eq("_id", itemId)).SingleAsync())["Url"].AsString.Should().Be("https://hooks.example.com/v3");

        // 8. ... no token: 401 (C10) ...
        (await SendAsync(client, HttpMethod.Get, _gets[0], token: null)).Status.Should().Be(HttpStatusCode.Unauthorized);

        // 9. ... and cannot read (C16); with the permission a real IAM token reads the masked config (H14).
        var granted = api.IssueJwt("webhook-admin-jwt", [_permission]);
        foreach (var get in _gets)
        {
            var (status, text) = await SendAsync(client, HttpMethod.Get, get, noGrant);
            status.Should().Be(HttpStatusCode.Forbidden, get);
            text.Should().NotContain("hooks.example.com").And.NotContain(_secret);

            var allowed = await SendAsync(client, HttpMethod.Get, get, granted);
            allowed.Status.Should().Be(HttpStatusCode.OK, get);
            allowed.Body.Should().Contain("\"secret\":\"********\"").And.NotContain(_secret);
        }

        await Rows.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
    }
}
