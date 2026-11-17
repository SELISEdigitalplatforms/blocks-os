using Api.Composition;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace Api.Tests;

public sealed class ApiStartupTests
{
    [Theory]
    [InlineData("/api")]
    [InlineData("os")]
    public void A_swagger_path_base_fails_startup(string pathBase)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SwaggerOptions:PathBase"] = pathBase })
            .Build();

        var check = () => ApiStartup.EnsureNoSwaggerPathBase(configuration);

        check.Should().Throw<InvalidOperationException>().WithMessage("*PathBase*");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void No_path_base_passes(string? pathBase)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SwaggerOptions:PathBase"] = pathBase })
            .Build();

        var check = () => ApiStartup.EnsureNoSwaggerPathBase(configuration);

        check.Should().NotThrow();
    }

    [Fact]
    public void The_api_appsettings_set_no_path_base()
    {
        foreach (var file in Directory.GetFiles(RepoPaths.ApiProject, "appsettings*.json"))
        {
            var configuration = new ConfigurationBuilder().AddJsonFile(file).Build();
            configuration["SwaggerOptions:PathBase"].Should().BeNullOrEmpty(Path.GetFileName(file));
        }
    }
}
