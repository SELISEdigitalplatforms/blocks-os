using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Configuration.DomainService.Actions;
using Configuration.DomainService.Actions.Transfer;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>Action switches in a transfer file (story #258): every action with its switches, name keys, catalog check, switch writes.</summary>
public sealed class ActionTransferItemsTests
{
    private static readonly Dictionary<string, string> NoPayload = [];

    private readonly Mock<IActionsService> _actions = new();
    private readonly List<UpdateActionRequest> _updates = [];

    public ActionTransferItemsTests()
    {
        _actions.Setup(a => a.GetsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new ActionView("iam.user.created", "User created", "iam", NoPayload, Workflow: true, Function: false, Webhook: true),
            new ActionView("iam.user.deleted", "User deleted", "iam", NoPayload, Workflow: false, Function: false, Webhook: false),
            new ActionView("fn.billing.paid", "Paid", "function", NoPayload, Workflow: false, Function: false, Webhook: false),
        ]);
        _actions.Setup(a => a.UpdateAsync(It.IsAny<UpdateActionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<UpdateActionRequest, CancellationToken>((r, _) => _updates.Add(r))
            .ReturnsAsync(ServiceOutcome<bool>.Ok(true));
    }

    private ActionTransferItems Sut() => new(_actions.Object);

    [Fact]
    public async Task Export_writes_every_action_with_its_switches_on_or_off()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Select(i => i.ToJsonString()).Should().Equal(
            """{"name":"iam.user.created","workflow":true,"function":false,"webhook":true}""",
            """{"name":"iam.user.deleted","workflow":false,"function":false,"webhook":false}""",
            """{"name":"fn.billing.paid","workflow":false,"function":false,"webhook":false}""");
    }

    [Fact]
    public async Task Export_of_chosen_names_keeps_their_order_and_an_unknown_one_is_item_not_found()
    {
        (await Sut().ExportAsync(["fn.billing.paid", "iam.user.created"], CancellationToken.None))
            .Select(i => i["name"]!.GetValue<string>()).Should().Equal("fn.billing.paid", "iam.user.created");

        var act = () => Sut().ExportAsync(["iam.user.unknown"], CancellationToken.None);
        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ItemNotFound);
    }

    [Fact]
    public async Task Find_answers_every_action_by_its_exact_name_with_the_name_as_id()
    {
        var found = await Sut().FindAsync(["iam.user.created", "iam.user.deleted", "IAM.USER.CREATED"], CancellationToken.None);

        found.Select(f => f.Id).Should().Equal("iam.user.created", "iam.user.deleted");
    }

    [Fact]
    public async Task A_new_action_not_in_the_catalog_here_is_blocked()
    {
        var reviews = new List<TransferItemReview>
        {
            new(0, new JsonObject { ["name"] = "iam.user.deleted", ["webhook"] = true }, "iam.user.deleted", null),
            new(1, new JsonObject { ["name"] = "fn.other", ["function"] = true }, "fn.other", null),
        };

        await Sut().CheckAsync(reviews, CancellationToken.None);

        reviews[0].IsBlocked.Should().BeFalse();
        reviews[1].BlockedCode.Should().Be(DataTransferCodes.ReferenceMissing);
        reviews[1].BlockedValues!["name"]!.GetValue<string>().Should().Be("fn.other");
    }

    [Fact]
    public async Task Create_switches_on_the_targets_the_file_has_on()
    {
        var id = await Sut().CreateAsync(new JsonObject { ["name"] = "iam.user.deleted", ["workflow"] = true, ["webhook"] = true }, CancellationToken.None);

        id.Should().Be("iam.user.deleted");
        _updates.Select(u => (u.Name, u.Target, u.Enabled)).Should().Equal(("iam.user.deleted", "workflow", true), ("iam.user.deleted", "webhook", true));
    }

    [Fact]
    public async Task Update_changes_only_the_switches_that_differ()
    {
        var existing = (await Sut().FindAsync(["iam.user.created"], CancellationToken.None))[0];

        await Sut().UpdateAsync(existing, new JsonObject { ["name"] = "iam.user.created", ["workflow"] = true, ["function"] = true }, CancellationToken.None);

        _updates.Select(u => (u.Target, u.Enabled)).Should().Equal(("function", true), ("webhook", false));
    }

    [Fact]
    public async Task A_refused_switch_is_a_row_reason()
    {
        _actions.Setup(a => a.UpdateAsync(It.Is<UpdateActionRequest>(r => r.Target == "workflow"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceOutcome<bool>.BadRequest(ActionErrorCodes.ActionNotFound));
        _actions.Setup(a => a.UpdateAsync(It.Is<UpdateActionRequest>(r => r.Target == "webhook"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceOutcome<bool>.BadRequest(ActionErrorCodes.InvalidTarget));

        var missing = () => Sut().CreateAsync(new JsonObject { ["name"] = "iam.user.deleted", ["workflow"] = true }, CancellationToken.None);
        (await missing.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ReferenceMissing);

        var invalid = () => Sut().CreateAsync(new JsonObject { ["name"] = "iam.user.deleted", ["webhook"] = true }, CancellationToken.None);
        var error = (await invalid.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be(DataTransferCodes.ValidationFailed);
        error.Values!["field"].Should().Be("webhook");
    }
}
