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
    public void The_five_areas_are_left_out_of_a_configured_value()
    {
        // The value merged from the old consoles' secret documents (dev): it names the five areas, which would send the
        // switcher to their old hosts. They are one app now, reached through the shell's launcher.
        const string merged = "blocks-os,blocks-iam,blocks-logic,blocks-data,blocks-localization,blocks-monitor,"
                              + "blocks-release,blocks-studio,blocks-utilities,blocks-agents";

        FrontendRuntimeValues.AllowedServices(Config(("FrontendRuntime:BLOCKS_ALLOWED_SERVICES", merged)))
            .Should().Be("blocks-iam,blocks-release,blocks-studio,blocks-utilities,blocks-agents");
    }

    [Fact]
    public void Area_names_are_matched_ignoring_case_and_spaces()
    {
        FrontendRuntimeValues.AllowedServices(Config(("FrontendRuntime:BLOCKS_ALLOWED_SERVICES", " Blocks-Data , blocks-iam ,BLOCKS-OS")))
            .Should().Be("blocks-iam");
    }

    [Fact]
    public void A_value_naming_only_the_five_areas_falls_back_to_the_default()
    {
        FrontendRuntimeValues.AllowedServices(Config(("FrontendRuntime:BLOCKS_ALLOWED_SERVICES", "blocks-os,blocks-data")))
            .Should().Be(FrontendRuntimeValues.DefaultAllowedServices);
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
