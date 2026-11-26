using System.Net;
using System.Text.Json;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using Swashbuckle.AspNetCore.Swagger;

namespace Api.Tests.Hosting;

/// <summary>
/// Swagger (design §7.1): one UI, one OpenAPI document per area at <c>/swagger/&lt;area&gt;/swagger.json</c>, and the
/// old <c>/swagger/v1/swagger.json</c> kept (every area, as Genesis's UI asks for it). Operation ids are unique.
/// <para>
/// The documents are generated for real, through the running Api: Swashbuckle throws at generation time on duplicate
/// schema ids or conflicting actions, which a merged Api can hit although every controller compiles.
/// </para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SwaggerDocumentTests(ApiFactory api)
{
    private static readonly string[] HttpMethods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];

    public static TheoryData<string> AreaNames => [.. Areas.All.Order(StringComparer.Ordinal)];

    public static TheoryData<string> DocumentNames => [.. Areas.All.Order(StringComparer.Ordinal), "v1"];

    [Theory]
    [MemberData(nameof(DocumentNames))]
    public void Document_generates(string documentName)
    {
        var provider = api.Services.GetRequiredService<ISwaggerProvider>();

        var generate = () => provider.GetSwagger(documentName);

        generate.Should().NotThrow("Swashbuckle must build the {0} document (schema ids, conflicting actions)", documentName);
        generate().Paths.Should().NotBeEmpty();
    }

    [Theory]
    [MemberData(nameof(DocumentNames))]
    public void Document_title_is_the_product_name(string documentName)
    {
        var provider = api.Services.GetRequiredService<ISwaggerProvider>();

        provider.GetSwagger(documentName).Info.Title.Should().Be("Blocks OS Latest",
            "every document shows the product name; the UI's definition list names the area");
    }

    [Theory]
    [MemberData(nameof(AreaNames))]
    public async Task Area_document_is_served_anonymously_and_holds_exactly_its_area(string area)
    {
        using var document = await GetDocumentAsync($"/swagger/{area}/swagger.json");

        var operations = Operations(document).ToList();
        operations.Should().NotBeEmpty();
        operations.Where(o => !IsUnderArea(area, o.Path)).Select(o => $"{o.Method} {o.Path}")
            .Should().BeEmpty("the {0} document holds only paths under its area", area);

        // Every action of the area is in its document (nothing dropped by the per-area split).
        var expected = AreaActions(area);
        operations.Select(o => $"{o.Method} {o.Path}".ToUpperInvariant()).Should().BeEquivalentTo(expected,
            "the {0} document lists every {0} action once", area);

        // Tags group by area too, so the one UI keeps areas apart.
        operations.SelectMany(o => o.Tags).Should().OnlyContain(t => t.StartsWith(area + " ", StringComparison.Ordinal),
            "every {0} operation is tagged with its area", area);
    }

    [Theory]
    [MemberData(nameof(DocumentNames))]
    public async Task Operation_ids_are_present_and_unique(string documentName)
    {
        using var document = await GetDocumentAsync($"/swagger/{documentName}/swagger.json");

        var operations = Operations(document).ToList();
        operations.Where(o => string.IsNullOrEmpty(o.OperationId)).Select(o => $"{o.Method} {o.Path}")
            .Should().BeEmpty("every operation in {0} has an operation id", documentName);
        operations.GroupBy(o => o.OperationId, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => $"{g.Key}: {string.Join(", ", g.Select(o => $"{o.Method} {o.Path}"))}")
            .Should().BeEmpty("operation ids are unique in {0}", documentName);
    }

    [Fact]
    public async Task Old_v1_document_still_lists_every_area()
    {
        using var document = await GetDocumentAsync("/swagger/v1/swagger.json");

        var operations = Operations(document).ToList();
        foreach (var area in Areas.All)
        {
            operations.Where(o => IsUnderArea(area, o.Path)).Should().HaveCount(AreaActions(area).Count, "v1 keeps every {0} operation", area);
        }

        operations.Should().HaveCount(Areas.All.Sum(a => AreaActions(a).Count), "v1 holds the five areas and nothing else");
    }

    [Fact]
    public async Task Ui_lists_every_area_document_and_v1()
    {
        using var client = AnonymousClient();

        // The UI's script carries its config object; each "url" is relative to the UI page.
        var script = await client.GetStringAsync("/swagger/index.js");
        var page = new Uri("http://" + ApiFactory.TenantHost + "/swagger/index.html");
        var listed = System.Text.RegularExpressions.Regex.Matches(script, "\"url\":\"([^\"]+)\"")
            .Select(m => new Uri(page, m.Groups[1].Value).AbsolutePath)
            .ToList();

        listed.Should().BeEquivalentTo(Areas.All.Append("v1").Select(name => $"/swagger/{name}/swagger.json"),
            "the one UI offers each area's document and the old v1 document");
    }

    [Fact]
    public async Task Unknown_document_is_404()
    {
        using var client = AnonymousClient();

        using var response = await client.GetAsync("/swagger/nope/swagger.json");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>Swagger runs before authentication and tenant validation, as on the old hosts: no token, any host.</summary>
    private HttpClient AnonymousClient()
    {
        var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = null;
        return client;
    }

    private async Task<JsonDocument> GetDocumentAsync(string url)
    {
        using var client = AnonymousClient();
        using var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, "{0} is served anonymously ({1})", url, body.Length > 400 ? body[..400] : body);
        return JsonDocument.Parse(body);
    }

    private static bool IsUnderArea(string area, string path) =>
        path.StartsWith($"/api/{area}/", StringComparison.OrdinalIgnoreCase)
        // logic's SES receiver stays outside /api (design §7.1).
        || (area == Areas.Logic && path.StartsWith("/logic/", StringComparison.OrdinalIgnoreCase));

    /// <summary>The area's (METHOD /path) pairs as ApiExplorer describes them: what its document must list.</summary>
    private HashSet<string> AreaActions(string area) =>
        api.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items
            .SelectMany(g => g.Items)
            .Where(d => d.ActionDescriptor is ControllerActionDescriptor c
                && string.Equals(AreaRouteConvention.AreaFromNamespace(c.ControllerTypeInfo.Namespace), area, StringComparison.OrdinalIgnoreCase))
            .Select(d => $"{d.HttpMethod} /{RemoveConstraints(d.RelativePath!)}".ToUpperInvariant())
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Swashbuckle writes <c>{id:guid}</c> as <c>{id}</c> and drops the query string.</summary>
    private static string RemoveConstraints(string relativePath)
    {
        var path = relativePath.Split('?')[0];
        return System.Text.RegularExpressions.Regex.Replace(path, @"\{(\*{0,2})([^}:=?]+)[^}]*\}", "{$2}");
    }

    private sealed record Operation(string Method, string Path, string? OperationId, IReadOnlyList<string> Tags);

    private static IEnumerable<Operation> Operations(JsonDocument document)
    {
        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var item in path.Value.EnumerateObject().Where(p => HttpMethods.Contains(p.Name)))
            {
                var id = item.Value.TryGetProperty("operationId", out var operationId) ? operationId.GetString() : null;
                var tags = item.Value.TryGetProperty("tags", out var t) ? t.EnumerateArray().Select(x => x.GetString()!).ToList() : [];
                yield return new Operation(item.Name.ToUpperInvariant(), path.Name, id, tags);
            }
        }
    }
}
