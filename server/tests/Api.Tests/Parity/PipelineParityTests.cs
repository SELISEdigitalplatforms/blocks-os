using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Blocks.Hosting.Routing;
using FluentAssertions;

namespace Api.Tests.Parity;

/// <summary>
/// Each area behaves on <c>/api/&lt;area&gt;</c> as its old host did (design §7.4), against the values recorded at the
/// cut-off in <c>Parity/pipeline-&lt;area&gt;.json</c>: one representative endpoint's response headers, the
/// unknown-path status, an error body and the form limit. Rows are added as areas fold in.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PipelineParityTests(ApiFactory api)
{
    [Theory]
    [InlineData(Areas.Os)]
    [InlineData(Areas.Localization)]
    [InlineData(Areas.Data)]
    [InlineData(Areas.Monitor)]
    [InlineData(Areas.Logic)]
    public async Task Area_behaves_as_old_host(string area)
    {
        using var recorded = JsonDocument.Parse(File.ReadAllText(RepoPaths.Output("Parity", $"pipeline-{area}.json")));
        var root = recorded.RootElement;
        using var client = api.CreateTenantClient();

        // Representative endpoint: status and headers, at the area path and (os) the legacy path.
        var endpoint = root.GetProperty("endpoint");
        var headers = root.GetProperty("headers");
        var paths = new List<string> { endpoint.GetProperty("path").GetString()! };
        if (endpoint.TryGetProperty("legacyPath", out var legacy)) paths.Add(legacy.GetString()!);
        foreach (var path in paths)
        {
            using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(endpoint.GetProperty("method").GetString()!), path));
            ((int)response.StatusCode).Should().Be(endpoint.GetProperty("status").GetInt32(), path);
            AssertHeaders(response, headers, path);
        }

        if (root.TryGetProperty("headersAlsoOn", out var alsoOn))
        {
            foreach (var path in alsoOn.EnumerateArray().Select(p => p.GetString()!))
            {
                using var response = await client.GetAsync(path);
                AssertHeaders(response, headers, path);
            }
        }

        // Unknown path.
        var unknown = root.GetProperty("unknownPath");
        foreach (var name in new[] { "path", "legacyPath" })
        {
            if (!unknown.TryGetProperty(name, out var p)) continue;
            using var response = await client.GetAsync(p.GetString());
            ((int)response.StatusCode).Should().Be(unknown.GetProperty("status").GetInt32(), p.GetString());
            response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/html", "an unknown /api path never gets the console");
        }

        // Error body.
        var error = root.GetProperty("errorBody");
        using (var request = new HttpRequestMessage(new HttpMethod(error.GetProperty("method").GetString()!), error.GetProperty("path").GetString()))
        using (var response = await client.SendAsync(request))
        {
            ((int)response.StatusCode).Should().Be(error.GetProperty("status").GetInt32());
            (await response.Content.ReadAsStringAsync()).Should().Be(error.GetProperty("body").GetString());
            response.Headers.NonValidated.TryGetValues("WWW-Authenticate", out var challenge).Should().BeTrue();
            challenge.ToString().Should().Be(error.GetProperty("wwwAuthenticate").GetString());
        }

        // Wrong verb on a real route.
        var wrongVerb = root.GetProperty("wrongVerb");
        using (var request = new HttpRequestMessage(new HttpMethod(wrongVerb.GetProperty("method").GetString()!), wrongVerb.GetProperty("path").GetString()))
        using (var response = await client.SendAsync(request))
        {
            ((int)response.StatusCode).Should().Be(wrongVerb.GetProperty("status").GetInt32());
            response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/html", "a wrong verb on /api never gets the console");
        }

        // Form limit: one byte over is refused before the action runs; at the limit minus the envelope it binds. Every area
        // records either a formLimit or an explicit "noFormEndpoints": true (an area that cannot bind a form); a file with
        // neither fails, so the limit cannot be forgotten. A formLimit with no path records the limit for an area with
        // nothing to post to (its value and the reason are still required).
        var hasFormLimit = root.TryGetProperty("formLimit", out var form);
        var noForms = root.TryGetProperty("noFormEndpoints", out var noFormsValue) && noFormsValue.ValueKind == JsonValueKind.True;
        (hasFormLimit || noForms).Should().BeTrue($"pipeline-{area}.json needs a formLimit or \"noFormEndpoints\": true");
        hasFormLimit.Should().Be(!noForms, "formLimit and noFormEndpoints exclude each other");
        if (hasFormLimit && !form.TryGetProperty("path", out _))
        {
            var recordedLimit = form.GetProperty("multipartBodyLengthLimit").GetInt64();
            recordedLimit.Should().BePositive();
            var applied = area switch
            {
                Areas.Data => Api.Composition.DataArea.FormLimitBytes,
                Areas.Monitor => Api.Composition.MonitorArea.FormLimitBytes,
                _ => throw new InvalidOperationException($"area {area} records a path-less formLimit with no applied limit to compare"),
            };
            recordedLimit.Should().Be(applied, $"the recorded {area} form limit is the one the host applies");
            form.GetProperty("note").GetString().Should().NotBeNullOrWhiteSpace();
        }
        else if (hasFormLimit)
        {
            var limit = form.GetProperty("multipartBodyLengthLimit").GetInt64();
            using (var response = await PostFileAsync(client, form, (int)limit + 1))
            {
                ((int)response.StatusCode).Should().Be(form.GetProperty("overLimitStatus").GetInt32());
                response.Content.Headers.ContentType?.MediaType.Should().Be(form.GetProperty("overLimitContentType").GetString());
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                foreach (var key in form.GetProperty("overLimitKeys").EnumerateArray())
                {
                    body.RootElement.TryGetProperty(key.GetString()!, out _).Should().BeTrue($"the error body has '{key.GetString()}'");
                }
            }

            using (var response = await PostFileAsync(client, form, (int)limit - 64 * 1024))
            {
                var text = await response.Content.ReadAsStringAsync();
                (response.StatusCode == HttpStatusCode.BadRequest && text.Contains("Multipart body length limit", StringComparison.OrdinalIgnoreCase))
                    .Should().BeFalse("a file under the limit is not refused by the form reader");
            }
        }
    }

    private static async Task<HttpResponseMessage> PostFileAsync(HttpClient client, JsonElement form, int size)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(new byte[size]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file, form.GetProperty("field").GetString()!, "cert.cer");
        var request = new HttpRequestMessage(HttpMethod.Post, form.GetProperty("path").GetString()) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        return await client.SendAsync(request);
    }

    private static void AssertHeaders(HttpResponseMessage response, JsonElement expected, string path)
    {
        foreach (var header in expected.EnumerateObject())
        {
            // Unparsed, so the value is compared as the server sent it.
            string? value = response.Headers.NonValidated.TryGetValues(header.Name, out var h) ? h.ToString()
                : response.Content.Headers.NonValidated.TryGetValues(header.Name, out var c) ? c.ToString() : null;
            value.Should().NotBeNull($"{path} sends {header.Name}");
            if (header.Value.GetString() != "*")
            {
                value.Should().Be(header.Value.GetString(), $"{path} {header.Name}");
            }
        }
    }
}
