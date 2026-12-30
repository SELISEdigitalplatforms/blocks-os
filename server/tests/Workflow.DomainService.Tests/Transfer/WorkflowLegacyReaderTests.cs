using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using FluentAssertions;
using Workflow.DomainService.Transfer;

namespace Workflow.DomainService.Tests.Transfer;

/// <summary>Reading v0 (legacy) and v1 files through the workflow area (spec #284 6.2): conversion, masked values, unknown properties.</summary>
public sealed class WorkflowLegacyReaderTests
{
    /// <summary>What preview and apply do with the stored file: unwrap with the area's options, then the area's preparation.</summary>
    private static UnwrappedEnvelope Read(string json)
    {
        var area = new WorkflowTransferArea();
        var helper = TransferTestKit.Helper();
        var envelope = helper.Unwrap(System.Text.Encoding.UTF8.GetBytes(json), area.ReadOptions);
        area.Prepare(envelope, helper);
        return envelope;
    }

    private static JsonObject LegacyRoot()
    {
        var node = TransferTestKit.Node("n1", "httpRequest", new JsonObject { ["headers"] = new JsonObject { ["Authorization"] = "__REDACTED__" } });
        node["pinData"] = new JsonArray(new JsonObject { ["x"] = 1 });
        return new JsonObject
        {
            ["name"] = "Old flow",
            ["settings"] = new JsonObject(),
            ["nodes"] = new JsonArray(node),
            ["edges"] = new JsonArray(),
            ["itemId"] = "old-id",
        };
    }

    [Fact]
    public void ReadV0RootIsOneItemWithoutPinData()
    {
        var items = WorkflowLegacyReader.Read(LegacyRoot());

        items.Should().ContainSingle();
        var item = items![0];
        item["name"]!.GetValue<string>().Should().Be("Old flow");
        item["description"]!.GetValue<string>().Should().BeEmpty();
        item.ContainsKey("itemId").Should().BeFalse();
        item["nodes"]![0]!.AsObject().ContainsKey("pinData").Should().BeFalse();
    }

    [Theory]
    [InlineData("{\"format\":\"x\",\"name\":\"a\",\"nodes\":[],\"edges\":[],\"settings\":{}}")]
    [InlineData("{\"name\":\" \",\"nodes\":[],\"edges\":[],\"settings\":{}}")]
    [InlineData("{\"name\":\"a\",\"nodes\":{},\"edges\":[],\"settings\":{}}")]
    [InlineData("{\"name\":\"a\",\"nodes\":[],\"edges\":[]}")]
    [InlineData("[]")]
    public void ReadNotAV0RootIsNull(string json) => WorkflowLegacyReader.Read(JsonNode.Parse(json)!).Should().BeNull();

    [Fact]
    public void ImportReadLegacyFileListsItsMaskedValues()
    {
        var envelope = Read(LegacyRoot().ToJsonString());

        envelope.IsLegacy.Should().BeTrue();
        envelope.Items.Should().ContainSingle();
        envelope.MaskedValues.Should().ContainSingle(m => m.ItemKey == "0" && m.Field == "nodes[n1].parameters.headers.Authorization" && m.Kind == MaskedValue.KindMasked);
    }

    [Fact]
    public void ImportReadV1FileDropsUnknownItemProperties()
    {
        var item = TransferTestKit.Item("A", [TransferTestKit.Node("n1", "manual", category: "trigger")], sourceId: "w1");
        item["isPublished"] = true;
        item["tenantId"] = "other";
        var file = new JsonObject
        {
            ["format"] = WorkflowTransferFormat.Name,
            ["schemaVersion"] = 1,
            ["exportedAt"] = "2026-12-01T00:00:00Z",
            ["items"] = new JsonArray(item),
            ["secretNames"] = new JsonArray(),
            ["maskedValues"] = new JsonArray(),
        };

        var envelope = Read(file.ToJsonString());

        envelope.IsLegacy.Should().BeFalse();
        envelope.Items[0].Select(p => p.Key).Should().BeEquivalentTo("sourceId", "name", "description", "settings", "nodes", "edges");
    }

    [Fact]
    public void ImportReadOtherFormatIsWrongFormat()
    {
        var file = new JsonObject { ["format"] = "blocks.other", ["schemaVersion"] = 1, ["items"] = new JsonArray(new JsonObject()) };

        var act = () => Read(file.ToJsonString());

        act.Should().Throw<DataTransferException>().Which.Code.Should().Be(DataTransferCodes.WrongFormat);
    }

    [Fact]
    public void TheAreaIsMatchedByIdWithUpdateCopySkipInTheWorkflowFolder()
    {
        var area = new WorkflowTransferArea();

        area.KeyKind.Should().Be(Blocks.DataTransfer.Areas.TransferKeyKind.Id);
        area.RowChoice.Should().Be(Blocks.DataTransfer.Areas.TransferRowChoice.UpdateCopySkip);
        area.StorageFolder.Should().Be("Workflow");
        area.JobQueue.Should().Be(DataTransferQueues.Jobs);
    }
}
