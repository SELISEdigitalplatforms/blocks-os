using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Localization.DomainService.Services;
using Microsoft.Extensions.Configuration;

namespace Api.Tests.Localization;

/// <summary>
/// Spec #374 §6.1 and H13, story #372: the shipped appsettings of the Api and the Worker, read through localization's
/// area view, carry <c>Provider = BlocksAgents</c>, <c>ModelSelectionEnabled = false</c> and the GPT-4o Mini ids in
/// every environment (the catalogue entry has the same id in dev, stg and prod), and no file sets
/// <c>Ai:CatalogTenantId</c>: each environment takes its own root tenant from <c>FrontendRuntime:BLOCKS_X_BLOCKS_KEY</c>
/// in the secret document, as Blocks Studio does.
/// </summary>
public sealed class LocalizationAiSettingsFileTests
{
    private const string ModelId = "f33b30ce-87e0-41fd-b88c-4914af0ea383";

    public static TheoryData<string> Hosts => new()
    {
        Path.Combine("src", "Hosts", "Api"),
        Path.Combine("src", "Hosts", "Workers", "Worker")
    };

    private static readonly string[] Environments = ["dev", "stg", "prod", "Development"];

    private static IConfiguration View(string host, string environment)
    {
        var folder = Path.Combine(RepoPaths.Server, host);
        var root = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(folder, "appsettings.json"), optional: false)
            .AddJsonFile(Path.Combine(folder, $"appsettings.{environment}.json"), optional: true)
            .Build();
        return new AreaConfiguration(root).For(Areas.Localization);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void H13_every_environment_carries_the_provider_the_flag_and_the_model_ids(string host)
    {
        foreach (var environment in Environments)
        {
            var settings = LocalizationAiSettings.Read(View(host, environment));

            settings.Provider.Should().Be(LocalizationAiSettings.BlocksAgentsProvider, environment);
            settings.UsesBlocksAgents.Should().BeTrue(environment);
            settings.ModelSelectionEnabled.Should().BeFalse(environment);
            settings.AllowedModelIds.Should().Equal(new[] { ModelId }, environment);
            settings.DefaultModelId.Should().Be(ModelId, environment);
        }
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void No_file_sets_the_catalogue_tenant_so_the_root_tenant_key_decides(string host)
    {
        foreach (var environment in Environments)
        {
            View(host, environment)[LocalizationAiSettings.CatalogTenantIdKey].Should().BeNull(environment);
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
