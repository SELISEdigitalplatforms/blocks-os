using Api.Composition;
using Api.Composition.Data;
using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace Api.Tests.Data;

/// <summary>
/// The merged console has its own launcher for the five areas, so genesis's header switcher
/// (<c>BLOCKS_ALLOWED_SERVICES</c>) must list only the external apps. The default lives in code so it also holds for
/// hosts whose appsettings carry no <c>FrontendRuntime</c> section; a configured value still wins.
/// </summary>
public sealed class AllowedServicesTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value))
            .Build();

    [Fact]
    public void Defaults_to_the_external_apps_only()
    {
        var ids = FrontendRuntimeValues.AllowedServices(Config())!.Split(',');

        ids.Should().BeEquivalentTo("blocks-iam", "blocks-agents", "blocks-utilities", "blocks-release", "blocks-studio");
        ids.Should().NotContain(["blocks-os", "blocks-data", "blocks-logic", "blocks-localization", "blocks-monitor"]);
    }

    [Fact]
    public void A_configured_value_wins_over_the_default()
    {
        FrontendRuntimeValues.AllowedServices(Config(("FrontendRuntime:BLOCKS_ALLOWED_SERVICES", " blocks-release ")))
            .Should().Be("blocks-release");
    }

    [Fact]
    public async Task The_rewriter_fills_the_token_in_the_shipped_runtime_config_with_the_default()
    {
        var wwwroot = Directory.CreateTempSubdirectory("allowed-services").FullName;
        try
        {
            var file = Path.Combine(wwwroot, "runtime-config.js");
            await File.WriteAllTextAsync(file, "BLOCKS_ALLOWED_SERVICES: \"__BLOCKS_ALLOWED_SERVICES__\"");

            await RuntimeConfigRewriter.RewriteRuntimeConfigAsync(wwwroot, Config(), ApiStartup.ComputedRuntimeTokens);

            var written = await File.ReadAllTextAsync(file);
            written.Should().Contain("blocks-agents").And.NotContain("__BLOCKS_ALLOWED_SERVICES__");
        }
        finally
        {
            Directory.Delete(wwwroot, recursive: true);
        }
    }
}
