using System.Reflection;
using Blocks.Genesis;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Shared.Tests.Hosting;

public class AreaRouteConventionTests
{
    /// <summary>Genesis's own prefix convention (internal), registered the way ConfigureApi does it.</summary>
    private static IApplicationModelConvention GenesisPrefixConvention() =>
        (IApplicationModelConvention)Activator.CreateInstance(
            typeof(IBlocksSecret).Assembly.GetType("Blocks.Genesis.ApiRoutePrefixConvention", throwOnError: true)!,
            "api")!;

    private static async Task<IReadOnlyList<string>> RouteTemplatesAsync(bool areaConventionFirstInCode)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        if (areaConventionFirstInCode) builder.Services.AddAreaRouteConvention();

        // As Genesis ConfigureApi: AddControllers inserting its prefix convention at index 0.
        builder.Services
            .AddControllers(options => options.Conventions.Insert(0, GenesisPrefixConvention()))
            .AddApplicationPart(typeof(AreaRouteConventionTests).Assembly);

        if (!areaConventionFirstInCode) builder.Services.AddAreaRouteConvention();

        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        var templates = app.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText!)
            .ToList();
        await app.StopAsync();
        return templates;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Controller_level_route_gets_the_area_after_the_genesis_prefix(bool areaConventionFirstInCode)
    {
        var templates = await RouteTemplatesAsync(areaConventionFirstInCode);

        templates.Should().Contain("api/data/Files/Get");
    }

    [Fact]
    public async Task Controller_route_already_starting_with_api_gets_the_area_once()
    {
        var templates = await RouteTemplatesAsync(false);

        templates.Should().Contain("api/data/Legacy/Get");
    }

    [Fact]
    public async Task Absolute_api_action_route_gets_the_area()
    {
        var templates = await RouteTemplatesAsync(false);

        templates.Should().Contain("api/logic/fn/{id}");
    }

    [Fact]
    public async Task Other_absolute_action_route_is_left_alone()
    {
        var templates = await RouteTemplatesAsync(false);

        templates.Should().Contain("logic/SesEvents/Receive");
    }

    [Fact]
    public async Task No_route_is_doubled_or_unprefixed()
    {
        var templates = await RouteTemplatesAsync(false);

        templates.Should().NotContain(t => t.Contains("api/api/", StringComparison.OrdinalIgnoreCase));
        templates.Should().NotContain(t => t.StartsWith("data/api", StringComparison.OrdinalIgnoreCase));
        templates.Should().NotContain(t => t.StartsWith("logic/api", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Api.Controllers.Os.ProjectController", "os")]
    [InlineData("Api.Controllers.Data.Gateway.GatewayController", "data")]
    [InlineData("Api.Controllers.Localization.KeyController", "localization")]
    [InlineData("Some.Prefix.Api.Controllers.Monitor.MonitorController", "monitor")]
    [InlineData("Blocks.Genesis.HealthController", null)]
    public void Area_comes_from_the_namespace_segment_after_Api_Controllers(string fullName, string? expected)
    {
        var lastDot = fullName.LastIndexOf('.');
        AreaRouteConvention.AreaFromNamespace(fullName[..lastDot]).Should().Be(expected);
    }

    [Fact]
    public void Unknown_area_namespace_fails_fast()
    {
        var act = () => AreaRouteConvention.AreaFromNamespace("Api.Controllers.Bogus");

        act.Should().Throw<InvalidOperationException>().WithMessage("*Bogus*");
    }

    [Theory]
    [InlineData("Api.Controllers")]
    [InlineData("BlocksOs.Api.Controllers")]
    public void Controller_directly_in_Api_Controllers_fails_fast(string controllerNamespace)
    {
        var act = () => AreaRouteConvention.AreaFromNamespace(controllerNamespace);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*'{controllerNamespace}' names no area*");
    }

    [Fact]
    public void Controller_directly_in_Api_Controllers_fails_the_convention()
    {
        var model = new ApplicationModel();
        model.Controllers.Add(new ControllerModel(typeof(Api.Controllers.NoAreaController).GetTypeInfo(), []));

        var act = () => new AreaRouteConvention().Apply(model);

        act.Should().Throw<InvalidOperationException>().WithMessage("*names no area*");
    }

    [Fact]
    public void Convention_is_inserted_ahead_of_genesis()
    {
        var services = new ServiceCollection();
        services.AddControllers(options => options.Conventions.Insert(0, GenesisPrefixConvention()));
        services.AddAreaRouteConvention();

        var conventions = services.BuildServiceProvider()
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<MvcOptions>>().Value.Conventions;

        conventions[0].Should().BeOfType<AreaRouteConvention>();
        conventions.IndexOf(conventions.Single(c => c.GetType().Name == "ApiRoutePrefixConvention"))
            .Should().BeGreaterThan(0);
    }

    [Fact]
    public void Areas_are_exactly_the_five()
    {
        Areas.All.Should().BeEquivalentTo(["os", "data", "logic", "localization", "monitor"]);
        typeof(Areas).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!)
            .Should().BeEquivalentTo(Areas.All);
    }
}
