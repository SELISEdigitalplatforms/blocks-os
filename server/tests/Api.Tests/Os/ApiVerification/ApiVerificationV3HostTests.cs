using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Blocks.Secrets;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Api.Tests.Os.ApiVerification;

/// <summary>
/// blocks-os#653 in the running Api: the three reCAPTCHA v3 endpoints over HTTP (§6.2, C4) with their answers and
/// error bodies (§6.3), and the shared check of Genesis 4.8.0 on a protected blocks-os API with a v3 row and a
/// simulated Google answer (H13, C6): no token, a passing score, a low score, and unusable v3 settings while a
/// working reCAPTCHA v2 configuration exists.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ApiVerificationV3HostTests(ApiFactory api)
{
    private const string Get = "/api/os/captcha-v3/get";
    private const string Save = "/api/os/captcha-v3/save";
    private const string Delete = "/api/os/captcha-v3/delete";
    private const string Protected = "/api/os/Secrets/value?secretId=v3-host-test";
    private const string GoogleSecret = "google-secret-value";

    private IMongoCollection<BsonDocument> KeyValues() => api.RootDatabase.GetCollection<BsonDocument>("KeyValueStores");

    private IMongoCollection<BsonDocument> Rules() => api.RootDatabase.GetCollection<BsonDocument>(ApiVerificationRule.CollectionName);

    private static readonly BsonDocument V3Filter = new("Key", "captcha-v3");

    private HttpClient UserClient(string userId)
    {
        var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken(userId));
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);
        return client;
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) request.Content = JsonContent.Create(body);
        return request;
    }

    private async Task SeedPermissionAsync(string resource)
    {
        var permissions = api.RootDatabase.GetCollection<BsonDocument>("Permissions");
        var row = new BsonDocument { { "Resource", resource }, { "OrganizationId", "default" } };
        await permissions.ReplaceOneAsync(row, row, new ReplaceOptions { IsUpsert = true });
    }

    private Task InsertV3Async(bool isEnable, string siteKey = "v3-site", string? secretId = "v3-secret", double threshold = 0.5) =>
        KeyValues().InsertOneAsync(new BsonDocument
        {
            { "_id", Guid.NewGuid().ToString("N") },
            { "Key", "captcha-v3" },
            { "Value", new BsonDocument { { "IsEnable", isEnable }, { "CaptchaKey", siteKey }, { "SecretId", (BsonValue?)secretId ?? BsonNull.Value }, { "Threshold", threshold } } },
        });

    private Task InsertRuleAsync(string apiName) =>
        Rules().InsertOneAsync(new BsonDocument
        {
            { "_id", Guid.NewGuid().ToString() },
            { "ApiName", apiName },
            { "ApiNameKey", apiName },
            { "Service", "blocks-os-net-react" },
            { "RequireCaptcha", true },
            { "RequireMfa", false },
            { "AllowUserless", false },
            { "AllowBackground", false },
        });

    // ---- the three endpoints ----

    [Fact]
    public async Task The_endpoints_need_a_signed_in_caller()
    {
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);

        using var get = await client.GetAsync(Get);
        using var save = await client.PostAsJsonAsync(Save, new { });
        using var delete = await client.DeleteAsync(Delete);

        new[] { get.StatusCode, save.StatusCode, delete.StatusCode }.Should().AllBeEquivalentTo(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("GET", Get, "blocks-os::secret-config::get")]
    [InlineData("POST", Save, "blocks-os::secret-config::save")]
    [InlineData("DELETE", Delete, "blocks-os::secret-config::delete")]
    public async Task Without_the_permission_the_answer_is_403_and_nothing_changes(string method, string path, string permission)
    {
        await SeedPermissionAsync(permission);
        await KeyValues().DeleteManyAsync(V3Filter);
        await InsertV3Async(isEnable: false);
        try
        {
            using var client = api.CreateTenantClient();
            using var request = Request(new HttpMethod(method), path, api.IssueJwt("v3-no-grant"), method == "POST" ? new { captchaKey = "changed" } : null);
            using var response = await client.SendAsync(request);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var row = await KeyValues().Find(V3Filter).SingleAsync();
            row["Value"]["CaptchaKey"].AsString.Should().Be("v3-site");
        }
        finally
        {
            await KeyValues().DeleteManyAsync(V3Filter);
        }
    }

    [Fact]
    public async Task The_answers_and_error_bodies_are_the_documented_ones()
    {
        await KeyValues().DeleteManyAsync(V3Filter);
        using var client = UserClient("v3-admin");
        try
        {
            using var none = await client.GetAsync(Get);
            none.StatusCode.Should().Be(HttpStatusCode.NotFound);

            using var deleteNone = await client.DeleteAsync(Delete);
            deleteNone.StatusCode.Should().Be(HttpStatusCode.OK);
            (await deleteNone.Content.ReadAsStringAsync()).Should().Contain("\"isSuccess\":true");

            using var threshold = await client.PostAsJsonAsync(Save, new { captchaKey = "k", threshold = 1.01 });
            threshold.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using (var json = JsonDocument.Parse(await threshold.Content.ReadAsStringAsync()))
            {
                json.RootElement.GetProperty("isSuccess").GetBoolean().Should().BeFalse();
                json.RootElement.GetProperty("errors").GetProperty("code").GetString().Should().Be("captcha_v3_threshold_invalid");
            }

            using var siteKey = await client.PostAsJsonAsync(Save, new { isEnable = true, captchaKey = " " });
            (await siteKey.Content.ReadAsStringAsync()).Should().Contain("\"code\":\"captcha_v3_site_key_required\"");

            using var secret = await client.PostAsJsonAsync(Save, new { isEnable = true, captchaKey = "k" });
            (await secret.Content.ReadAsStringAsync()).Should().Contain("\"code\":\"captcha_v3_secret_required\"");

            using var wrongType = await client.PostAsync(Save, new StringContent("{\"threshold\":\"high\"}", System.Text.Encoding.UTF8, "application/json"));
            wrongType.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await KeyValues().CountDocumentsAsync(V3Filter)).Should().Be(0, "no refused save writes anything");

            using var saved = await client.PostAsJsonAsync(Save, new { captchaKey = " site " });
            var savedBody = await saved.Content.ReadAsStringAsync();
            saved.StatusCode.Should().Be(HttpStatusCode.OK, savedBody);
            using (var json = JsonDocument.Parse(savedBody))
            {
                var root = json.RootElement;
                root.GetProperty("isEnable").GetBoolean().Should().BeFalse();
                root.GetProperty("captchaKey").GetString().Should().Be("site");
                root.GetProperty("threshold").GetDouble().Should().Be(0.5);
                root.GetProperty("secretStatus").GetString().Should().Be("none");
                root.GetProperty("isUsable").GetBoolean().Should().BeFalse();
                root.TryGetProperty("captchaRuleCount", out _).Should().BeTrue();
                root.TryGetProperty("id", out _).Should().BeFalse();
                root.TryGetProperty("captchaSecret", out _).Should().BeFalse();
            }

            using var read = await client.GetAsync(Get);
            read.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await KeyValues().DeleteManyAsync(V3Filter);
        }
    }

    [Fact]
    public async Task Deleting_v3_that_is_on_while_a_rule_needs_captcha_and_nothing_else_is_usable_is_a_409_with_the_count()
    {
        await KeyValues().DeleteManyAsync(V3Filter);
        const string rule = "os.v3-host-test.none";
        await Rules().DeleteManyAsync(new BsonDocument("ApiNameKey", rule));
        var before = await Rules().CountDocumentsAsync(new BsonDocument("RequireCaptcha", true));
        await InsertV3Async(isEnable: true, secretId: null);
        await InsertRuleAsync(rule);
        using var client = UserClient("v3-admin");
        try
        {
            using var response = await client.DeleteAsync(Delete);

            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.Conflict, body);
            using var json = JsonDocument.Parse(body);
            json.RootElement.GetProperty("errors").GetProperty("code").GetString().Should().Be("captcha_required_by_api_rules");
            json.RootElement.GetProperty("errors").GetProperty("count").GetString().Should().Be((before + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            (await KeyValues().CountDocumentsAsync(V3Filter)).Should().Be(1);
        }
        finally
        {
            await Rules().DeleteManyAsync(new BsonDocument("ApiNameKey", rule));
            await KeyValues().DeleteManyAsync(V3Filter);
        }
    }

    // ---- the shared check with v3 (H13, C6) ----

    [Fact]
    public async Task With_v3_on_a_protected_api_checks_the_v3_token_action_and_score()
    {
        await KeyValues().DeleteManyAsync(V3Filter);
        await Rules().DeleteManyAsync(new BsonDocument("ApiNameKey", "os.secret.get-value"));
        var secrets = new FakeSecrets([]);
        var secretId = secrets.Add(GoogleSecret);
        var v2SecretId = secrets.Add("v2-secret");
        await InsertV3Async(isEnable: true, secretId: secretId, threshold: 0.5);
        await InsertRuleAsync("os.secret.get-value");
        CaptchaProviderStub.Instance.Reset();
        CaptchaProviderStub.Instance.Responder = form => form["response"] switch
        {
            "good-token" => """{"success":true,"score":0.9,"action":"os_secret_get_value"}""",
            "low-token" => """{"success":true,"score":0.1,"action":"os_secret_get_value"}""",
            _ => """{"success":false}""",
        };
        using var overrideSecrets = TestOverrides.Use<ISecretService>(secrets);
        using var client = UserClient("v3-caller");
        try
        {
            // No token: refused within a minute (rules are cached 30 s), with the v3 details of S1.
            var refused = await UntilAsync(client, null, r => r.Status == HttpStatusCode.Forbidden && r.Body.Contains(ApiVerificationConstants.VerificationRequired));
            refused.Body.Should().Contain("\"CaptchaVersion\":\"v3\"").And.Contain("\"CaptchaSiteKey\":\"v3-site\"").And.Contain("\"CaptchaAction\":\"os_secret_get_value\"");

            // A token with the right action and a sufficient score: the API runs.
            var passed = await CallAsync(client, "good-token");
            passed.Status.Should().NotBe(HttpStatusCode.Forbidden, passed.Body);
            passed.Status.Should().NotBe(HttpStatusCode.ServiceUnavailable, passed.Body);
            CaptchaProviderStub.Instance.Forms.Should().Contain(f => f["secret"] == GoogleSecret && f["response"] == "good-token");

            // A low score: captcha_invalid.
            var low = await CallAsync(client, "low-token");
            low.Status.Should().Be(HttpStatusCode.Forbidden, low.Body);
            low.Body.Should().Contain(ApiVerificationConstants.CaptchaInvalid);

            // v3 on but not usable (its secret archived) while a working reCAPTCHA v2 configuration exists: 503.
            secrets.Items[secretId] = ("Deleted", GoogleSecret);
            await KeyValues().InsertOneAsync(new BsonDocument
            {
                { "_id", Guid.NewGuid().ToString("N") },
                { "Key", "captcha" },
                { "Value", new BsonDocument { { "IsEnable", true }, { "Provider", "recaptcha" }, { "CaptchaKey", "v2-site" }, { "SecretId", v2SecretId } } },
            });
            var unusable = await CallAsync(client, "good-token");
            unusable.Status.Should().Be(HttpStatusCode.ServiceUnavailable, unusable.Body);
            unusable.Body.Should().Contain(ApiVerificationConstants.VerificationUnavailable);
        }
        finally
        {
            await Rules().DeleteManyAsync(new BsonDocument("ApiNameKey", "os.secret.get-value"));
            await KeyValues().DeleteManyAsync(V3Filter);
            await KeyValues().DeleteManyAsync(new BsonDocument { { "Key", "captcha" }, { "Value.CaptchaKey", "v2-site" } });
            CaptchaProviderStub.Instance.Reset();
        }

        await UntilAsync(client, null, r => !r.Body.Contains(ApiVerificationConstants.VerificationRequired));
    }

    private static async Task<(HttpStatusCode Status, string Body)> CallAsync(HttpClient client, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Protected);
        if (token is not null) request.Headers.Add(ApiVerificationConstants.CaptchaTokenHeader, token);
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<(HttpStatusCode Status, string Body)> UntilAsync(
        HttpClient client, string? token, Func<(HttpStatusCode Status, string Body), bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var result = await CallAsync(client, token);
            if (done(result) || DateTime.UtcNow > deadline)
            {
                done(result).Should().BeTrue($"the rule change is seen within a minute (last answer {(int)result.Status}: {result.Body})");
                return result;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

/// <summary>
/// Stands in for Google's siteverify in the Api's captcha client (registered in <see cref="ApiFactory"/>): records each
/// form it receives and answers from <see cref="Responder"/> (a 404 when none is set). Never reaches the network.
/// </summary>
public sealed class CaptchaProviderStub : HttpMessageHandler
{
    /// <summary>Genesis's named client for the captcha provider call.</summary>
    public const string HttpClientName = "Blocks.ApiVerification.Captcha";

    public static CaptchaProviderStub Instance { get; } = new();

    private readonly ConcurrentQueue<IReadOnlyDictionary<string, string>> _forms = new();

    public Func<IReadOnlyDictionary<string, string>, string>? Responder { get; set; }

    public IReadOnlyList<IReadOnlyDictionary<string, string>> Forms => [.. _forms];

    public void Reset()
    {
        _forms.Clear();
        Responder = null;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var text = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var form = text.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : string.Empty, StringComparer.Ordinal);
        _forms.Enqueue(form);
        var answer = Responder?.Invoke(form);
        return answer is null
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, System.Text.Encoding.UTF8, "application/json") };
    }
}
