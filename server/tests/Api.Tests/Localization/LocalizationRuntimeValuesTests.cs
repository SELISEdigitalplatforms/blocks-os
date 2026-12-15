using Api.Composition;
using Api.Composition.Localization;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace Api.Tests.Localization;

/// <summary>Spec #375 §6.4, H9: the runtime flag comes from localization's area view, the value the endpoints read.</summary>
public sealed class LocalizationRuntimeValuesTests
{
    private const string Token = "__BLOCKS_LOCALIZATION_AI_MODEL_SELECTION__";

    private static IConfigurationRoot Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Theory]
    [InlineData("true", "true")]
    [InlineData("True", "true")]
    [InlineData("false", "false")]
    [InlineData("", "false")]
    [InlineData("yes", "false")]
    public void H9_the_area_value_decides(string value, string expected)
    {
        LocalizationRuntimeValues.AiModelSelection(Config(("Areas:Localization:Ai:ModelSelectionEnabled", value))).Should().Be(expected);
    }

    [Fact]
    public void H9_an_unset_flag_is_false()
    {
        LocalizationRuntimeValues.AiModelSelection(Config()).Should().Be("false");
    }

    [Fact]
    public void H9_a_top_level_value_is_seen_through_the_view_and_the_area_value_beats_it()
    {
        LocalizationRuntimeValues.AiModelSelection(Config(("Ai:ModelSelectionEnabled", "true"))).Should().Be("true");
        LocalizationRuntimeValues.AiModelSelection(Config(("Ai:ModelSelectionEnabled", "true"), ("Areas:Localization:Ai:ModelSelectionEnabled", "false")))
            .Should().Be("false");
    }

    [Fact]
    public void H9_another_areas_value_is_ignored()
    {
        LocalizationRuntimeValues.AiModelSelection(Config(("Areas:Data:Ai:ModelSelectionEnabled", "true"))).Should().Be("false");
    }

    [Fact]
    public void H9_the_token_is_one_of_the_computed_runtime_tokens()
    {
        ApiStartup.ComputedRuntimeTokens.Should().ContainKey(Token);
        ApiStartup.ComputedRuntimeTokens[Token](Config(("Areas:Localization:Ai:ModelSelectionEnabled", "true"))).Should().Be("true");
    }
}
