using System.Text.Json.Nodes;
using FluentAssertions;
using static Shared.Tests.DataTransfer.DataTransferTestSupport;

namespace Shared.Tests.DataTransfer;

public class DiffTests
{
    private sealed class Thing
    {
        public string Name { get; set; } = string.Empty;

        public List<string> Tags { get; set; } = [];

        public Settings? Settings { get; set; }
    }

    private sealed class Settings
    {
        public string? WorkflowId { get; set; }
    }

    [Fact]
    public void Example9()
    {
        var changes = Helper().CheckDiff(new Thing { Name = "a", Tags = ["x"] }, new Thing { Name = "b", Tags = ["x"] }, ["name", "tags", "missing"]);

        changes.Should().ContainSingle();
        changes[0].Field.Should().Be("name");
        changes[0].Mine!.GetValue<string>().Should().Be("a");
        changes[0].Incoming!.GetValue<string>().Should().Be("b");
    }

    [Fact]
    public void NestedPaths_ArrayIndexes_GivenOrder_DuplicatesRemoved()
    {
        var mine = JsonNode.Parse("""{"settings":{"alert":{"workflowId":"w1"}},"nodes":[{"name":"a"},{"name":"b"}],"same":1}""");
        var incoming = JsonNode.Parse("""{"settings":{"alert":{"workflowId":"w2"}},"nodes":[{"name":"a"},{"name":"c"}],"same":1}""");

        var changes = Helper().CheckDiff(mine, incoming, ["nodes[1].name", "settings.alert.workflowId", "nodes[0].name", "same", "nodes[1].name", "nodes[5].name"]);

        changes.Select(c => c.Field).Should().Equal("nodes[1].name", "settings.alert.workflowId");
    }

    [Fact]
    public void ObjectKeyOrderIsIgnored_ArrayOrderIsKept()
    {
        var mine = JsonNode.Parse("""{"o":{"a":1,"b":2},"arr":[1,2]}""");
        var incoming = JsonNode.Parse("""{"o":{"b":2,"a":1},"arr":[2,1]}""");

        Helper().CheckDiff(mine, incoming, ["o", "arr"]).Select(c => c.Field).Should().Equal("arr");
    }

    [Fact]
    public void MissingOnOneSide_IsNullThere()
    {
        var changes = Helper().CheckDiff(new Thing { Name = "a" }, new Thing { Name = "a", Settings = new Settings { WorkflowId = "w" } }, ["settings.workflowId"]);

        changes.Should().ContainSingle();
        changes[0].Mine.Should().BeNull();
        changes[0].Incoming!.GetValue<string>().Should().Be("w");
    }

    [Fact]
    public void NullMine_EveryNonNullIncomingIsAChange()
    {
        var changes = Helper().CheckDiff<Thing>(null, new Thing { Name = "a" }, ["name", "tags", "settings"]);

        changes.Select(c => c.Field).Should().Equal("name", "tags");
    }

    [Fact]
    public void ReturnedNodes_AreDetachedCopies()
    {
        var mine = JsonNode.Parse("""{"o":{"a":1}}""");
        var incoming = JsonNode.Parse("""{"o":{"a":2}}""");

        var change = Helper().CheckDiff(mine, incoming, ["o"]).Single();

        change.Mine!.Parent.Should().BeNull();
        mine!["o"]!["a"]!.GetValue<int>().Should().Be(1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a..b")]
    [InlineData(".a")]
    [InlineData("a[")]
    [InlineData("a[x]")]
    [InlineData("a]")]
    [InlineData("[0]")]
    public void MalformedPath_IsArgumentException(string path)
    {
        var act = () => Helper().CheckDiff(new Thing(), new Thing(), [path]);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EmptyOrNullProperties_IsArgumentException()
    {
        var empty = () => Helper().CheckDiff(new Thing(), new Thing(), []);
        var none = () => Helper().CheckDiff(new Thing(), new Thing(), null!);

        empty.Should().Throw<ArgumentException>();
        none.Should().Throw<ArgumentException>();
    }
}
