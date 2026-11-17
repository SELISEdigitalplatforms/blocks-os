using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Composition.Os;
using Api.Tests.Parity;
using Blocks.Hosting.Routing;
using Blocks.Secrets;
using FluentAssertions;
using Identifier.DomainService.Access;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Api.Tests.Routing;

/// <summary>
/// Old os URLs keep working (an old os-host path goes to the area that serves it, os by default), and os's MVC
/// filters stay on os's controllers. Rows for other areas' legacy paths go in <see cref="LegacyAreaRoutes"/>.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class LegacyOsTests(ApiFactory api)
{
    private static readonly Type[] OsFilterTypes =
    [
        typeof(SecretExceptionFilter),
        typeof(DataValidationExceptionFilter),
        typeof(OrganizationAccessDeniedExceptionFilter),
        typeof(ProjectPolicyFilter),
    ];

    [Theory]
    [InlineData("/api/Version")]
    [InlineData("/api/OS/Version")]
    public async Task Legacy_and_area_paths_give_the_same_answer(string path)
    {
        using var client = api.CreateTenantClient();

        using var areaResponse = await client.GetAsync("/api/os/Version");
        using var response = await client.GetAsync(path);

        areaResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(await areaResponse.Content.ReadAsStringAsync());
    }

    [Theory]
    [MemberData(nameof(LegacyAreaRoutes.Rows), MemberType = typeof(LegacyAreaRoutes))]
    public void A_legacy_path_goes_to_the_area_that_serves_it(string method, string path, string area)
    {
        var resolver = api.Services.GetRequiredService<LegacyOsRouteResolver>();

        resolver.ResolveArea(method, path).Should().Be(area);
    }

    [Fact]
    public void Every_os_snapshot_path_still_goes_to_os()
    {
        var resolver = api.Services.GetRequiredService<LegacyOsRouteResolver>();
        var json = File.ReadAllText(RepoPaths.Output("Parity", "snapshot", Areas.Os + ".json"));
        var snapshot = JsonSerializer.Deserialize<List<EndpointParityTests.SnapshotEntry>>(
            json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var legacy = snapshot.Where(e => e.Template.StartsWith("api/", StringComparison.OrdinalIgnoreCase)).ToList();

        legacy.Should().HaveCountGreaterThan(100);
        // Matched by an os endpoint, not merely os by default.
        legacy.Where(e => !resolver.AreasServing(e.Method, SamplePath(e.Template)).Contains(Areas.Os))
            .Select(e => $"{e.Method} {e.Template}")
            .Should().BeEmpty();
        legacy.Where(e => resolver.ResolveArea(e.Method, SamplePath(e.Template)) != Areas.Os)
            .Select(e => $"{e.Method} {e.Template}")
            .Should().BeEmpty();
    }

    [Theory]
    [InlineData("/api/NoSuchController/NoSuchAction")]
    [InlineData("/api/Version/NoSuchAction")]
    [InlineData("/api/Key/Gets")] // localization's branch drops this row
    public async Task A_legacy_path_no_os_endpoint_matches_is_404_and_not_the_console(string path)
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/html");
    }

    [Fact]
    public void Os_filters_are_on_every_os_action_and_nowhere_global()
    {
        var mvc = api.Services.GetRequiredService<IOptions<MvcOptions>>().Value;
        mvc.Filters.Select(FilterType).Should().NotIntersectWith(OsFilterTypes, "os filters must not run for other areas");

        var osActions = api.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
            .Where(a => a.ControllerTypeInfo.Namespace == "Api.Controllers.Os")
            .ToList();

        osActions.Should().NotBeEmpty();
        foreach (var action in osActions)
        {
            action.FilterDescriptors.Select(d => FilterType(d.Filter)).Should().Contain(OsFilterTypes, action.DisplayName);
        }
    }

    [Fact]
    public void Os_filter_convention_skips_controllers_of_other_areas()
    {
        var application = new ApplicationModel();
        var osController = new ControllerModel(typeof(global::Api.Controllers.Os.VersionController).GetTypeInfo(), []);
        var dataController = new ControllerModel(typeof(Probes.Api.Controllers.Data.ProbeController).GetTypeInfo(), []);
        application.Controllers.Add(osController);
        application.Controllers.Add(dataController);

        new OsFiltersConvention().Apply(application);

        osController.Filters.Select(FilterType).Should().Contain(OsFilterTypes);
        dataController.Filters.Should().BeEmpty();
    }

    /// <summary>A request path for a snapshot template: each parameter filled with a sample value.</summary>
    private static string SamplePath(string template) =>
        "/" + Regex.Replace(template, "{[^}]*}", "42");

    private static Type? FilterType(IFilterMetadata filter) => filter switch
    {
        TypeFilterAttribute t => t.ImplementationType,
        ServiceFilterAttribute s => s.ServiceType,
        _ => filter.GetType(),
    };
}
