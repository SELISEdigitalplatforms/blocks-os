using System.Net;
using System.Reflection;
using Api.Composition.Os;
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

/// <summary>Old os URLs keep working, and os's MVC filters stay on os's controllers.</summary>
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

    private static Type? FilterType(IFilterMetadata filter) => filter switch
    {
        TypeFilterAttribute t => t.ImplementationType,
        ServiceFilterAttribute s => s.ServiceType,
        _ => filter.GetType(),
    };
}
