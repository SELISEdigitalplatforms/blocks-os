using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;

namespace Api.Tests.Data;

/// <summary>
/// <c>POST /api/data/schema-exchange/import-data</c> through the whole Api (spec #385 §6.1, D25): the route is anonymous
/// for Genesis (no <c>ProtectedEndPoint</c>), so the service's own caller check answers, camelCase, with the status of
/// the body. Nothing is queued on these refusals (the service tests prove the rest of the table).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DataImportEndpointTests(ApiFactory api)
{
    private const string Path = "/api/data/schema-exchange/import-data";
    private const string Body = """{"schemaName":"Product","fileId":"f-1","messageCoRelationId":"c-1"}""";

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string? token, bool blocksKey = true, string body = Body)
    {
        using var client = api.CreateTenantClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (blocksKey)
            request.Headers.Add("x-blocks-key", api.TenantId);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    [Fact]
    public async Task Without_a_token_the_service_answers_401_AUTH_NOT_AUTHENTICATED()
    {
        var (status, body) = await PostAsync(token: null);

        status.Should().Be(HttpStatusCode.Unauthorized, body.GetRawText());
        body.GetProperty("httpStatusCode").GetInt32().Should().Be(401);
        body.GetProperty("message").GetString().Should().Be("AUTH_NOT_AUTHENTICATED");
        body.GetProperty("isSuccess").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task A_project_users_own_token_is_403_IMPORT_NOT_ALLOWED_D25()
    {
        var (status, body) = await PostAsync(api.IssueJwt("import-user"));

        status.Should().Be(HttpStatusCode.Forbidden, body.GetRawText());
        body.GetProperty("message").GetString().Should().Be("IMPORT_NOT_ALLOWED");
        body.GetProperty("errors").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"schemaName":5}""")]
    public async Task A_malformed_body_does_not_answer_before_the_caller_check_403_D25(string body)
    {
        var (status, response) = await PostAsync(api.IssueJwt("import-user"), body: body);

        status.Should().Be(HttpStatusCode.Forbidden, response.GetRawText());
        response.GetProperty("message").GetString().Should().Be("IMPORT_NOT_ALLOWED");
    }
}
