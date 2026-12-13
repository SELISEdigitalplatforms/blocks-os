using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using FluentAssertions;
using static Shared.Tests.DataTransfer.DataTransferTestSupport;

namespace Shared.Tests.DataTransfer;

public class ChoicesTests
{
    private static readonly IReadOnlyList<PreviewRow> _preview =
    [
        new PreviewRow { Key = "0", Status = "new", Fields = [new PreviewField { Field = "organizationId" }] },
        new PreviewRow { Key = "1", Status = "blocked", ReasonCode = "REFERENCE_MISSING" },
    ];

    private static ImportApplyRequest<JsonObject> Request(params ImportRowChoice[] rows) => new()
    {
        Items = [new JsonObject { ["name"] = "a" }, new JsonObject { ["name"] = "b" }],
        Rows = rows,
    };

    private static ImportRowChoice Choice(string key, string action, Dictionary<string, JsonNode?>? fields = null) =>
        new() { Key = key, Action = action, Fields = fields };

    [Fact]
    public void Example10_UnknownKey_IsInvalidChoices()
    {
        var act = () => Helper().ValidateChoices(Request(Choice("0", "create"), Choice("1", "create"), Choice("7", "skip")), _preview);

        var error = act.Should().Throw<DataTransferException>().Which;
        error.Code.Should().Be("INVALID_CHOICES");
        error.Status.Should().Be(400);
        error.Values!["key"].Should().Be("7");
    }

    [Fact]
    public void Example10_CreateOnBlocked_FailsOnlyThatRow()
    {
        var checks = Helper().ValidateChoices(Request(Choice("0", "create"), Choice("1", "create")), _preview);

        checks.Select(c => (c.Key, c.Action, c.ReasonCode)).Should().Equal(("0", "create", null), ("1", "create", "CHOICE_NOT_ALLOWED"));
    }

    [Fact]
    public void Example10_UnknownField_FailsThatRow()
    {
        var checks = Helper().ValidateChoices(Request(Choice("0", "create", new() { ["notAField"] = 1 })), _preview);

        checks[0].ReasonCode.Should().Be("CHOICE_NOT_ALLOWED");
    }

    [Fact]
    public void ValidChoices_OneCheckPerItem_InItemOrder_MissingIsSkip_FieldsCarried()
    {
        var checks = Helper().ValidateChoices(Request(Choice("0", "create", new() { ["organizationId"] = "org-2" })), _preview);

        checks.Should().HaveCount(2);
        checks[0].Key.Should().Be("0");
        checks[0].Action.Should().Be("create");
        checks[0].ReasonCode.Should().BeNull();
        checks[0].Fields["organizationId"]!.GetValue<string>().Should().Be("org-2");
        checks[1].Key.Should().Be("1");
        checks[1].Action.Should().Be("skip");
        checks[1].ReasonCode.Should().BeNull();
        checks[1].Fields.Should().BeEmpty();
    }

    [Fact]
    public void SkipOnBlocked_IsAllowed()
    {
        var checks = Helper().ValidateChoices(Request(Choice("1", "skip")), _preview);

        checks[1].Action.Should().Be("skip");
        checks[1].ReasonCode.Should().BeNull();
    }

    [Theory]
    [InlineData("01")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData("2")]
    [InlineData("")]
    [InlineData("a")]
    public void MalformedOrOutOfRangeKey_IsInvalidChoices(string key)
    {
        var act = () => Helper().ValidateChoices(Request(Choice(key, "skip")), _preview);

        act.Should().Throw<DataTransferException>().Which.Code.Should().Be("INVALID_CHOICES");
    }

    [Fact]
    public void RepeatedKey_IsInvalidChoices()
    {
        var act = () => Helper().ValidateChoices(Request(Choice("0", "create"), Choice("0", "skip")), _preview);

        var error = act.Should().Throw<DataTransferException>().Which;
        error.Code.Should().Be("INVALID_CHOICES");
        error.Values!["key"].Should().Be("0");
    }

    [Fact]
    public void UnknownAction_IsInvalidChoices()
    {
        var act = () => Helper().ValidateChoices(Request(Choice("0", "replace")), _preview);

        act.Should().Throw<DataTransferException>().Which.Code.Should().Be("INVALID_CHOICES");
    }

    [Fact]
    public void UpdateAndCopy_OnlyOnAMatchedRow_AndUpdateNeedsThePreviewHash()
    {
        var rows = new[]
        {
            new PreviewRow { Key = "0", Status = PreviewRow.StatusNew },
            new PreviewRow { Key = "1", Status = PreviewRow.StatusChanged, TargetId = "t", CurrentHash = "h1" },
            new PreviewRow { Key = "2", Status = PreviewRow.StatusSame, TargetId = "u", CurrentHash = "h2" },
            new PreviewRow { Key = "3", Status = PreviewRow.StatusChanged, TargetId = "v", CurrentHash = "h3" },
            new PreviewRow { Key = "4", Status = PreviewRow.StatusChanged, TargetId = "w", CurrentHash = "h4" },
        };
        var request = new ImportApplyRequest<JsonObject>
        {
            Items = [new JsonObject(), new JsonObject(), new JsonObject(), new JsonObject(), new JsonObject()],
            Rows =
            [
                new ImportRowChoice { Key = "0", Action = "update" },
                new ImportRowChoice { Key = "1", Action = "update", CurrentHash = "h1" },
                new ImportRowChoice { Key = "2", Action = "copy" },
                new ImportRowChoice { Key = "3", Action = "update", CurrentHash = "old" },
                new ImportRowChoice { Key = "4", Action = "create" },
            ],
        };

        var checks = Helper().ValidateChoices(request, rows);

        checks.Select(c => c.ReasonCode).Should().Equal("CHOICE_NOT_ALLOWED", null, null, "TARGET_CHANGED", "CHOICE_NOT_ALLOWED");
    }

    [Fact]
    public void ImportResult_From_CountsEachOutcome()
    {
        var result = ImportResult.From("blocks.logic.workflow-export",
        [
            new ImportResultRow { Key = "0", Outcome = "created", NewId = "n" },
            new ImportResultRow { Key = "1", Outcome = "skipped", ReasonCode = "SKIPPED_BY_USER" },
            new ImportResultRow { Key = "2", Outcome = "failed", ReasonCode = "CHOICE_NOT_ALLOWED" },
            new ImportResultRow { Key = "3", Outcome = "created", NewId = "m" },
        ]);

        (result.Created, result.Skipped, result.Failed).Should().Be((2, 1, 1));
        result.Rows.Should().HaveCount(4);
        result.Format.Should().Be("blocks.logic.workflow-export");
    }
}
