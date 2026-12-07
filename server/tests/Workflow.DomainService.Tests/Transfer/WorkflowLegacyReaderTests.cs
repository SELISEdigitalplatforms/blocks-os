using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using FluentAssertions;
using Moq;
using Workflow.DomainService.Transfer;

namespace Workflow.DomainService.Tests.Transfer;

/// <summary>ImportRead of v0 (legacy) and v1 files (spec #284 6.2): conversion, masked values, unknown properties.</summary>
public sealed class WorkflowLegacyReaderTests
{
    private static WorkflowImportPreviewService Service() =>
        new(TransferTestKit.Helper(), new WorkflowImportFieldRules(new FakeTargetReader(), TransferTestKit.Helper()), Mock.Of<IDataTransferJobService>(MockBehavior.Strict));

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
    public async Task ImportReadLegacyFileListsItsMaskedValuesAsync()
    {
        var envelope = await Service().ReadAsync(TransferTestKit.File(LegacyRoot().ToJsonString()), CancellationToken.None);

        envelope.IsLegacy.Should().BeTrue();
        envelope.Items.Should().ContainSingle();
        envelope.MaskedValues.Should().ContainSingle(m => m.ItemKey == "0" && m.Field == "nodes[n1].parameters.headers.Authorization" && m.Kind == MaskedValue.KindMasked);
    }

    [Fact]
    public async Task ImportReadV1FileDropsUnknownItemPropertiesAsync()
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

        var envelope = await Service().ReadAsync(TransferTestKit.File(file.ToJsonString()), CancellationToken.None);

        envelope.IsLegacy.Should().BeFalse();
        envelope.Items[0].Select(p => p.Key).Should().BeEquivalentTo("sourceId", "name", "description", "settings", "nodes", "edges");
    }

    [Fact]
    public async Task ImportReadOtherFormatIsWrongFormatAsync()
    {
        var file = new JsonObject { ["format"] = "blocks.other", ["schemaVersion"] = 1, ["items"] = new JsonArray(new JsonObject()) };

        var act = () => Service().ReadAsync(TransferTestKit.File(file.ToJsonString()), CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.WrongFormat);
    }

    [Fact]
    public async Task ImportReadNoFileIsFileRequiredAsync()
    {
        var act = () => Service().ReadAsync(null, CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.FileRequired);
    }
}
