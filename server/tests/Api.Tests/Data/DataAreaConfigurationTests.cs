using System.Reflection;
using Api.Composition;
using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using DataGateway.DomainService.Services.RegexAssistant;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Data;

/// <summary>
/// <c>AiCompletionUrl</c> and <c>ChatGptTemperature</c> may be kept per area (the per-area readers list in
/// <c>db-scripts/seed-root.js</c> allows it for data and localization): then the secret document has <c>Areas:Data:*</c> and <c>Areas:Localization:*</c>
/// and no root key. data's regex assistant must read data's view, as localization's assistant reads localization's (design
/// §7.6), or it gets no URL and fails.
/// </summary>
public sealed class DataAreaConfigurationTests
{
    [Fact]
    public async Task The_regex_assistant_reads_AiCompletionUrl_and_ChatGptTemperature_from_the_data_view()
    {
        var root = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Areas:Data:AiCompletionUrl"] = "https://data.test/v1/chat/completions",
            ["Areas:Data:ChatGptTemperature"] = "0.7",
            ["Areas:Localization:AiCompletionUrl"] = "https://localization.test/v1/chat/completions",
            ["Areas:Localization:ChatGptTemperature"] = "0.2",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(root);

        await services.AddDataAreaAsync(new AreaConfiguration(root), VaultType.OnPrem);
        await using var provider = services.BuildServiceProvider();
        var assistant = provider.GetRequiredService<IRegexAssistantService>();

        assistant.Should().BeOfType<RegexAssistantService>();
        Field(assistant, "_aiCompletionUrl").Should().Be("https://data.test/v1/chat/completions");
        Field(assistant, "_chatGptTemperature").Should().Be("0.7");
    }

    [Fact]
    public async Task A_root_value_is_still_read_when_no_area_value_is_set()
    {
        var root = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AiCompletionUrl"] = "https://root.test/v1/chat/completions",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(root);

        await services.AddDataAreaAsync(new AreaConfiguration(root), VaultType.OnPrem);
        await using var provider = services.BuildServiceProvider();
        var assistant = provider.GetRequiredService<IRegexAssistantService>();

        Field(assistant, "_aiCompletionUrl").Should().Be("https://root.test/v1/chat/completions");
        Field(assistant, "_chatGptTemperature").Should().Be("0.1", "the old default");
    }

    private static string? Field(object instance, string name) =>
        (string?)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance);
}
