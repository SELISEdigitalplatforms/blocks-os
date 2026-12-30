using System.Text;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using FluentAssertions;
using static Shared.Tests.DataTransfer.DataTransferTestSupport;

namespace Shared.Tests.DataTransfer;

public class ItemHashTests
{
    private const string _format = "blocks.logic.schedule-export";
    private static readonly EnvelopeReadOptions _v1 = new() { ExpectedFormat = _format, CurrentVersion = 1 };
    private static readonly EnvelopeSource _source = new() { Environment = "stg", ProjectName = "P" };

    private sealed class Item
    {
        public string? SourceId { get; set; }

        public string Name { get; set; } = string.Empty;

        public string? Note { get; set; }
    }

    [Fact]
    public void A_hash_is_64_lowercase_hex_and_the_same_for_the_same_content()
    {
        var helper = Helper();

        var hash = helper.ComputeHash(new Item { Name = "a" });

        hash.Should().MatchRegex("^[0-9a-f]{64}$");
        helper.ComputeHash(new Item { Name = "a" }).Should().Be(hash);
        helper.ComputeHash(new Item { Name = "b" }).Should().NotBe(hash);
    }

    [Fact]
    public void Key_order_and_null_properties_do_not_change_the_hash()
    {
        var helper = Helper();

        var a = helper.ComputeHash(JsonNode.Parse("""{"name":"a","nested":{"x":1,"y":[2,3]}}"""));
        var b = helper.ComputeHash(JsonNode.Parse("""{"nested":{"y":[2,3],"x":1},"note":null,"name":"a"}"""));

        b.Should().Be(a);
        helper.ComputeHash(JsonNode.Parse("""{"name":"a","nested":{"x":1,"y":[3,2]}}""")).Should().NotBe(a, "array order is content");
    }

    [Fact]
    public void Ignored_top_level_properties_are_left_out()
    {
        var helper = Helper();

        var stg = helper.ComputeHash(new Item { SourceId = "stg-1", Name = "a" }, ["sourceId"]);
        var dev = helper.ComputeHash(new Item { SourceId = "dev-9", Name = "a" }, ["sourceId"]);

        dev.Should().Be(stg);
        helper.ComputeHash(new Item { SourceId = "stg-1", Name = "a" }).Should().NotBe(stg);
    }

    [Fact]
    public void Wrap_writes_one_hash_per_item_and_an_import_reads_them_back_unchanged()
    {
        var helper = Helper();
        Item[] items = [new() { SourceId = "1", Name = "a" }, new() { SourceId = "2", Name = "b", Note = "n" }];

        var envelope = helper.Wrap(_format, 1, items, [], [], _source, ["sourceId"]);
        var read = helper.Unwrap(helper.Serialize(envelope), _v1);

        envelope.ItemHashes.Should().Equal(items.Select(i => helper.ComputeHash(i, ["sourceId"])));
        read.ItemHashes.Should().Equal(envelope.ItemHashes);
        read.Items.Select(i => helper.ComputeHash(i, ["sourceId"])).Should().Equal(read.ItemHashes, "an item read from the file hashes the same as when it was written");
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""["abc"]""")]
    [InlineData("""["ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789"]""")]
    [InlineData("""["0000000000000000000000000000000000000000000000000000000000000000","0000000000000000000000000000000000000000000000000000000000000000"]""")]
    [InlineData("""{"0":"x"}""")]
    public void Hashes_that_do_not_match_the_items_one_to_one_are_not_read(string hashes)
    {
        var file = $$"""{"format":"{{_format}}","schemaVersion":1,"items":[{"name":"x"}],"itemHashes":{{hashes}}}""";

        var read = Helper().Unwrap(Encoding.UTF8.GetBytes(file), _v1);

        read.ItemHashes.Should().BeEmpty();
        read.Items.Should().ContainSingle();
    }

    [Fact]
    public void A_file_without_hashes_still_imports()
    {
        var file = $$"""{"format":"{{_format}}","schemaVersion":1,"items":[{"name":"x"}]}""";

        var read = Helper().Unwrap(Encoding.UTF8.GetBytes(file), _v1);

        read.ItemHashes.Should().BeEmpty();
        read.Items.Should().ContainSingle();
    }
}
