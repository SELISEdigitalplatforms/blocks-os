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

    private static IConfigurationRoot Layers(params Dictionary<string, string?>[] sources)
    {
        var builder = new ConfigurationBuilder();
        foreach (var source in sources) builder.AddInMemoryCollection(source);
        return builder.Build();
    }

    [Fact]
    public void Later_source_top_level_value_beats_an_earlier_source_area_value()
    {
        var areas = new AreaConfiguration(Layers(
            new Dictionary<string, string?>() { ["Areas:Data:K"] = "file" },
            new Dictionary<string, string?>() { ["K"] = "doc" }));

        areas.For("data")["K"].Should().Be("doc");
    }

    [Fact]
    public void Within_one_source_the_area_value_beats_the_top_level_value()
    {
        var areas = new AreaConfiguration(Layers(
            new Dictionary<string, string?>() { ["Areas:Data:K"] = "area", ["K"] = "root" }));

        areas.For("data")["K"].Should().Be("area");
    }

    [Fact]
    public void Later_source_area_value_beats_an_earlier_source_top_level_value()
    {
        var areas = new AreaConfiguration(Layers(
            new Dictionary<string, string?>() { ["K"] = "file" },
            new Dictionary<string, string?>() { ["Areas:Data:K"] = "doc" }));

        areas.For("data")["K"].Should().Be("doc");
    }

    [Fact]
    public void Os_view_does_not_see_the_data_area_values()
    {
        var areas = new AreaConfiguration(Layers(
            new Dictionary<string, string?>() { ["Areas:Data:K"] = "file", ["Areas:Data:Nested:X"] = "1", ["Other"] = "o" }));

        var os = areas.For("os");

        os["Areas:Data:K"].Should().BeNull();
        os["K"].Should().BeNull();
        os.GetSection("Areas:Data").Exists().Should().BeFalse();
        os.GetSection("Areas").GetChildren().Should().BeEmpty();
        os["Other"].Should().Be("o");
    }

    private sealed class SmtpOptions
    {
        public string? Host { get; set; }
        public int Port { get; set; }
        public NestedOptions Nested { get; set; } = new();
    }

    private sealed class NestedOptions
    {
        public string? Name { get; set; }
        public string? Mode { get; set; }
    }

    [Fact]
    public void Binding_a_section_of_nested_keys_uses_lifted_values_per_source()
    {
        var areas = new AreaConfiguration(Layers(
            new Dictionary<string, string?>()
            {
                ["Smtp:Host"] = "file", ["Smtp:Port"] = "25", ["Smtp:Nested:Mode"] = "file",
                ["Areas:Data:Smtp:Nested:Name"] = "areaName", ["Areas:Data:Smtp:Host"] = "areaHost",
            },
            new Dictionary<string, string?>() { ["Smtp:Host"] = "doc" }));

        var view = areas.For("data");
        var options = view.GetSection("Smtp").Get<SmtpOptions>()!;

        options.Host.Should().Be("doc");
        options.Port.Should().Be(25);
        options.Nested.Name.Should().Be("areaName");
        options.Nested.Mode.Should().Be("file");
        view.GetSection("Smtp").GetChildren().Select(c => c.Key).Should().BeEquivalentTo(["Host", "Port", "Nested"]);
        view.GetSection("Smtp:Nested").GetChildren().Select(c => c.Key).Should().BeEquivalentTo(["Name", "Mode"]);
    }

    [Fact]
    public void Reload_token_forwards_to_the_root()
    {
        var root = Layers(new Dictionary<string, string?>() { ["K"] = "1" });
        var view = new AreaConfiguration(root).For("data");
        var token = view.GetReloadToken();

        root.Reload();

        token.HasChanged.Should().BeTrue();
    }
}
