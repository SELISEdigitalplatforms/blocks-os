using Blocks.Hosting.Configuration;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace Shared.Tests.Hosting;

public class AreaConfigurationTests
{
    private static IConfigurationRoot Root(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void Area_value_overrides_the_top_level_value()
    {
        var areas = new AreaConfiguration(Root(new()
        {
            ["AiCompletionUrl"] = "https://top.test",
            ["Areas:Localization:AiCompletionUrl"] = "https://localization.test",
        }));

        areas.For("localization")["AiCompletionUrl"].Should().Be("https://localization.test");
    }

    [Fact]
    public void Top_level_value_is_used_when_the_area_has_none()
    {
        var areas = new AreaConfiguration(Root(new()
        {
            ["AiCompletionUrl"] = "https://top.test",
            ["Areas:Data:AiCompletionUrl"] = "https://data.test",
        }));

        areas.For("localization")["AiCompletionUrl"].Should().Be("https://top.test");
    }

    [Fact]
    public void Another_area_does_not_see_the_area_values()
    {
        var areas = new AreaConfiguration(Root(new()
        {
            ["AiCompletionUrl"] = "https://top.test",
            ["Areas:Localization:AiCompletionUrl"] = "https://localization.test",
            ["Areas:Os:Other"] = "os",
        }));

        var os = areas.For("os");

        os["AiCompletionUrl"].Should().Be("https://top.test");
        os["Areas:Localization:AiCompletionUrl"].Should().BeNull();
        os.GetSection("Areas:Localization").Exists().Should().BeFalse();
        os.GetSection("Areas").GetChildren().Select(c => c.Key).Should().BeEquivalentTo(["Os"]);
    }

    [Fact]
    public void Sections_merge_area_and_top_level_keys()
    {
        var areas = new AreaConfiguration(Root(new()
        {
            ["Smtp:Host"] = "top",
            ["Smtp:Port"] = "25",
            ["Areas:Logic:Smtp:Host"] = "logic",
        }));

        var smtp = areas.For("logic").GetSection("Smtp");

        smtp["Host"].Should().Be("logic");
        smtp["Port"].Should().Be("25");
        smtp.GetChildren().Select(c => c.Key).Should().BeEquivalentTo(["Host", "Port"]);
    }

    [Fact]
    public void Area_name_is_case_insensitive_and_checked()
    {
        var areas = new AreaConfiguration(Root(new() { ["Areas:Monitor:Csp"] = "m" }));

        areas.For("Monitor")["Csp"].Should().Be("m");
        var act = () => areas.For("iam");
        act.Should().Throw<ArgumentException>().WithMessage("*iam*");
    }

    [Fact]
    public void View_follows_later_changes_to_the_root()
    {
        var root = Root(new() { ["Key"] = "1" });
        var view = new AreaConfiguration(root).For("data");

        root["Areas:Data:Key"] = "2";

        view["Key"].Should().Be("2");
    }
}
