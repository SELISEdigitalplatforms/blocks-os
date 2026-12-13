using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Localization.DomainService.Services;
using Microsoft.Extensions.Configuration;

namespace Api.Tests.Localization;

/// <summary>
/// Spec #374 §6.1 and H13: the shipped appsettings of the Api and the Worker, read through localization's area view,
/// carry <c>Provider = BlocksAgents</c> and <c>ModelSelectionEnabled = false</c> everywhere, the GPT-4o Mini ids and the
/// catalogue tenant on dev only, and no model ids on stg or prod (so every call there uses the Azure fallback).
/// </summary>
public sealed class LocalizationAiSettingsFileTests
{
    private const string DevModelId = "f33b30ce-87e0-41fd-b88c-4914af0ea383";
    private const string DevCatalogTenant = "f080a1bea04280a72149fd689d50a48c";

    public static TheoryData<string> Hosts => new()
    {
        Path.Combine("src", "Hosts", "Api"),
        Path.Combine("src", "Hosts", "Workers", "Worker")
    };

    private static LocalizationAiSettings Read(string host, string environment)
    {
        var folder = Path.Combine(RepoPaths.Server, host);
        var root = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(folder, "appsettings.json"), optional: false)
            .AddJsonFile(Path.Combine(folder, $"appsettings.{environment}.json"), optional: true)
            .Build();
        return LocalizationAiSettings.Read(new AreaConfiguration(root).For(Areas.Localization));
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void H13_dev_carries_the_provider_the_flag_the_model_ids_and_the_catalogue_tenant(string host)
    {
        var settings = Read(host, "dev");

        settings.Provider.Should().Be(LocalizationAiSettings.BlocksAgentsProvider);
        settings.UsesBlocksAgents.Should().BeTrue();
        settings.ModelSelectionEnabled.Should().BeFalse();
        settings.AllowedModelIds.Should().Equal(DevModelId);
        settings.DefaultModelId.Should().Be(DevModelId);
        settings.CatalogTenantId.Should().Be(DevCatalogTenant);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void H13_stg_and_prod_carry_the_provider_but_no_model_ids(string host)
    {
        foreach (var environment in new[] { "stg", "prod", "Development" })
        {
            var settings = Read(host, environment);

            settings.UsesBlocksAgents.Should().BeTrue(environment);
            settings.ModelSelectionEnabled.Should().BeFalse(environment);
            settings.AllowedModelIds.Should().BeEmpty(environment);
            settings.DefaultModelId.Should().BeEmpty(environment);
        }
    }

    [Fact]
    public void The_catalogue_tenant_defaults_to_the_frontend_key_through_the_view()
    {
        var root = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Areas:Localization:Ai:Provider"] = "BlocksAgents",
            ["FrontendRuntime:BLOCKS_X_BLOCKS_KEY"] = "frontend-tenant"
        }).Build();

        var settings = LocalizationAiSettings.Read(new AreaConfiguration(root).For(Areas.Localization));

        settings.UsesBlocksAgents.Should().BeTrue();
        settings.CatalogTenantId.Should().Be("frontend-tenant");
    }
}
