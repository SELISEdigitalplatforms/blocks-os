using Blocks.Hosting.Workers;
using FluentAssertions;

namespace Shared.Tests.Hosting;

public class WorkerModulesTests
{
    private static readonly string[] _known = ["os", "data", "logic", "monitor"];

    [Fact]
    public void Parse_blank_means_all()
    {
        WorkerModules.Parse(null, _known).Should().BeEquivalentTo(_known);
        WorkerModules.Parse("  ", _known).Should().BeEquivalentTo(_known);
    }

    [Fact]
    public void Parse_trims_lowercases_and_dedupes()
    {
        WorkerModules.Parse(" Logic, logic ,MONITOR", _known).Should().BeEquivalentTo(["logic", "monitor"]);
    }

    [Fact]
    public void Parse_rejects_unknown_names()
    {
        var act = () => WorkerModules.Parse("logic,lmt", _known);
        act.Should().Throw<InvalidOperationException>().Where(e => e.Message.Contains("lmt") && e.Message.Contains("os, data"));
    }

    [Fact]
    public void Parse_names_every_unknown_value()
    {
        var act = () => WorkerModules.Parse("foo,logic,bar", _known);
        act.Should().Throw<InvalidOperationException>().Where(e => e.Message.Contains("foo") && e.Message.Contains("bar"));
    }
    [Theory]
    [InlineData(",")]
    [InlineData(" , ")]
    [InlineData(",,")]
    public void Parse_rejects_a_value_with_no_names(string value)
    {
        var act = () => WorkerModules.Parse(value, _known);
        act.Should().Throw<InvalidOperationException>().Where(e => e.Message.Contains(WorkerModules.SectionKey));
    }
}
