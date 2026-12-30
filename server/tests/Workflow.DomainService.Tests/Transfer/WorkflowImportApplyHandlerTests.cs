using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Blocks.Genesis.DataAccess.Rules;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using Moq;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Transfer;
using static Workflow.DomainService.Tests.Transfer.TransferTestKit;

namespace Workflow.DomainService.Tests.Transfer;

/// <summary>The import job (spec #284 6.6, 6.7): rechecks, creates in file order with new ids, unpublished; per-row failures.</summary>
public sealed class WorkflowImportApplyHandlerTests : IDisposable
{
    private readonly FakeTargetReader _reader = new();
    private readonly Mock<IWorkflowRepository> _repo = new(MockBehavior.Strict);
    private readonly Mock<ILogger<WorkflowImportApplyHandler>> _logger = new();
    private readonly List<WorkflowEntity> _created = [];

    public WorkflowImportApplyHandlerTests()
    {
        SetContext("t1", "u1", "admin");
        _repo.Setup(r => r.CreateWorkflowAsync(It.IsAny<WorkflowEntity>())).Callback((WorkflowEntity w) => _created.Add(w)).Returns(Task.CompletedTask);
        // No workflow of the file is here unless a test says so: every row is new.
        _repo.Setup(r => r.GetVisibleWorkflowIdsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<bool?>())).ReturnsAsync([]);
    }

    public void Dispose() => BlocksContext.ClearContext();

    private WorkflowImportApplyHandler Handler() =>
        new(new WorkflowImportFieldRules(_reader, Helper()), Helper(), _repo.Object, new FixedTime(Now), _logger.Object);

    private Task<ImportResult> Apply(IReadOnlyList<JsonObject> items, params ImportRowChoice[] rows) =>
        Handler().ApplyAsync(new TransferImportContext("job-1", TransferAreas.Workflow, WorkflowTransferFormat.Name, items, [], 1, rows, SamePlace: true), CancellationToken.None);

    private static ImportRowChoice Create(string key, Dictionary<string, JsonNode?>? fields = null) =>
        new() { Key = key, Action = ImportRowChoice.ActionCreate, Fields = fields };

    private static JsonObject Simple(string name, string? sourceId = null, JsonObject? settings = null) =>
        Item(name, [Node("n1", "manual", new JsonObject { ["x"] = 1 }, "trigger")], settings: settings, sourceId: sourceId);

    [Fact]
    public async Task CreatesChosenRowsSkipsTheRestInFileOrderWithNewIdsUnpublishedAsync()
    {
        var a = Simple("A", "w-a");
        a["organizationId"] = "default";
        a["tags"] = new JsonArray("t1");
        a["language"] = "en";

        var result = await Apply([a, Simple("B"), Simple("C")], Create("0"), Create("2"));

        result.Format.Should().Be(WorkflowTransferFormat.Name);
        (result.Created, result.Skipped, result.Failed).Should().Be((2, 1, 0));
        result.Rows.Select(r => r.Outcome).Should().Equal("created", "skipped", "created");
        result.Rows[1].ReasonCode.Should().Be(DataTransferCodes.SkippedByUser);
        _created.Select(w => w.Name).Should().Equal("A", "C");
        var created = _created[0];
        created.ItemId.Should().Be(result.Rows[0].NewId).And.NotBe("w-a");
        created.TenantId.Should().Be("t1");
        created.IsPublished.Should().BeFalse();
        created.IsDirty.Should().BeTrue();
        created.PublishedVersionId.Should().BeNull();
        created.CreatedBy.Should().Be("u1");
        created.CreatedDate.Should().Be(Now.UtcDateTime);
        created.Description.Should().Be("about A");
        created.Tags.Should().Equal("t1");
        created.Language.Should().Be("en");
        created.Nodes.Should().ContainSingle().Which.Id.Should().NotBe("n1");
        created.Nodes[0].Parameters.ElementCount.Should().Be(0, "a manual trigger always has empty parameters");
    }

    [Fact]
    public async Task AnEmptyWorkflowIsCreatedEmptyAsync()
    {
        var result = await Apply([Item("Empty", [])], Create("0"));

        (result.Created, result.Failed).Should().Be((1, 0));
        _created.Should().ContainSingle().Which.Name.Should().Be("Empty");
        _created[0].Nodes.Should().BeEmpty();
        _created[0].Edges.Should().BeEmpty();
    }

    [Fact]
    public async Task AlertRemappedToCreatedErrorFlowKeptWhenVisibleElseClearedAndDisabledAsync()
    {
        _reader.AlertTargets.Add("visible");
        var errors = Item("Errors", [ErrorTrigger()], sourceId: "src-err");

        var result = await Apply(
            [errors, Simple("ToFile", settings: Alert("src-err")), Simple("ToVisible", settings: Alert("visible")), Simple("ToGone", settings: Alert("gone"))],
            Create("0"), Create("1"), Create("2"), Create("3"));

        result.Created.Should().Be(4);
        _created[1].Settings!.Alert!.WorkflowId.Should().Be(result.Rows[0].NewId);
        _created[1].Settings!.Alert!.IsEnabled.Should().BeTrue();
        _created[2].Settings!.Alert!.WorkflowId.Should().Be("visible");
        _created[3].Settings!.Alert!.WorkflowId.Should().BeNull();
        _created[3].Settings!.Alert!.IsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task AlertToAnInFileFlowThatFailedIsClearedAsync()
    {
        var errors = Item("Errors", [ErrorTrigger()], sourceId: "src-err");
        _repo.Setup(r => r.CreateWorkflowAsync(It.Is<WorkflowEntity>(w => w.Name == "Errors"))).ThrowsAsync(new InvalidOperationException("db"));

        var result = await Apply([errors, Simple("ToFile", settings: Alert("src-err"))], Create("0"), Create("1"));

        result.Rows[0].ReasonCode.Should().Be(DataTransferCodes.CreateFailed);
        _created.Should().ContainSingle();
        _created[0].Settings!.Alert!.WorkflowId.Should().BeNull();
        _created[0].Settings!.Alert!.IsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task AlertToAnInFileFlowNotChosenIsClearedAsync()
    {
        var errors = Item("Errors", [ErrorTrigger()], sourceId: "src-err");

        await Apply([errors, Simple("ToFile", settings: Alert("src-err"))], Create("1"));

        _created.Single().Settings!.Alert!.WorkflowId.Should().BeNull();
    }

    [Fact]
    public async Task ChosenFieldIsAppliedAsync()
    {
        _reader.Organizations.Add("org-2");
        var item = Simple("A");
        item["organizationId"] = "org-x";

        var result = await Apply([item], Create("0", new() { ["organizationId"] = "org-2" }));

        result.Created.Should().Be(1);
        _created.Single().OrganizationId.Should().Be("org-2");
    }

    [Fact]
    public async Task StaleMustExistReferenceFailsTheRowWithKindAndNameAsync()
    {
        _reader.Functions["f1"] = ["GET /a"];
        var item = Item("A", [Node("n1", "function", new JsonObject { ["functionId"] = "f9", ["route"] = "GET /a" })]);

        var result = await Apply([item, Simple("B")], Create("0"), Create("1"));

        result.Rows[0].Outcome.Should().Be("failed");
        result.Rows[0].ReasonCode.Should().Be(DataTransferCodes.ReferenceMissing);
        result.Rows[0].Values!["kind"]!.GetValue<string>().Should().Be("function");
        result.Rows[0].Values!["name"]!.GetValue<string>().Should().Be("f9");
        result.Rows[1].Outcome.Should().Be("created");
        _created.Select(w => w.Name).Should().Equal("B");
    }

    [Fact]
    public async Task ChosenFunctionFixesTheStaleReferenceAsync()
    {
        _reader.Functions["f1"] = ["GET /a"];
        var item = Item("A", [Node("n1", "function", new JsonObject { ["functionId"] = "f9", ["route"] = "GET /a" })]);

        var result = await Apply([item], Create("0", new() { ["nodes[n1].parameters.functionId"] = "f1" }));

        result.Created.Should().Be(1);
        _created.Single().Nodes[0].Parameters["functionId"].AsString.Should().Be("f1");
    }

    [Fact]
    public async Task FieldNotOfferedOrBlockedRowIsChoiceNotAllowedAsync()
    {
        var blocked = Item("B", [new JsonObject { ["id"] = "x" }]);

        var result = await Apply([Simple("A"), blocked], Create("0", new() { ["name"] = "hacked" }), Create("1"));

        result.Rows.Should().OnlyContain(r => r.Outcome == "failed" && r.ReasonCode == DataTransferCodes.ChoiceNotAllowed);
        _created.Should().BeEmpty();
    }

    [Fact]
    public async Task UnknownKeyFailsTheWholeJobWithoutWritesAsync()
    {
        var act = () => Apply([Simple("A")], Create("3"));

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.InvalidChoices);
        _created.Should().BeEmpty();
    }

    [Fact]
    public async Task WriteFailuresFailOnlyTheirRowAsync()
    {
        var validation = new DataValidationResult();
        validation.AddError("Name", "too long", "MaxLength");
        _repo.Setup(r => r.CreateWorkflowAsync(It.Is<WorkflowEntity>(w => w.Name == "V"))).ThrowsAsync(new DataValidationException(validation));
        _repo.Setup(r => r.CreateWorkflowAsync(It.Is<WorkflowEntity>(w => w.Name == "U"))).ThrowsAsync(new UnauthorizedAccessException("no"));
        _repo.Setup(r => r.CreateWorkflowAsync(It.Is<WorkflowEntity>(w => w.Name == "X"))).ThrowsAsync(new InvalidOperationException("stored value 123"));

        var result = await Apply([Simple("V"), Simple("U"), Simple("X"), Simple("OK")], Create("0"), Create("1"), Create("2"), Create("3"));

        result.Rows[0].ReasonCode.Should().Be(DataTransferCodes.ValidationFailed);
        result.Rows[0].Values!["fields"]!.AsArray().Select(f => f!.GetValue<string>()).Should().Equal("Name");
        result.Rows[1].ReasonCode.Should().Be(WorkflowTransferCodes.CreateNotAllowed);
        result.Rows[2].ReasonCode.Should().Be(DataTransferCodes.CreateFailed);
        result.Rows[3].Outcome.Should().Be("created");
        (result.Created, result.Failed).Should().Be((1, 3));
        _logger.Invocations.Select(i => i.Arguments.OfType<object>().FirstOrDefault(a => a is not LogLevel and not EventId)?.ToString() ?? string.Empty)
            .Should().NotContain(s => s.Contains("stored value 123", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WebhookUrlsUseTheNewIdsInBothShapesAsync()
    {
        var item = Item("Hook", [Node("hook", "webhook", new JsonObject { ["path"] = "hook" }, "trigger")]);

        var result = await Apply([item], Create("0"));

        var row = result.Rows.Single();
        var nodeId = _created.Single().Nodes.Single().Id;
        nodeId.Should().NotBe("hook");
        _created.Single().Nodes.Single().Parameters["path"].AsString.Should().Be(nodeId);
        row.WebhookUrls.Should().BeEquivalentTo(new[]
        {
            new ImportWebhookUrl { NodeId = nodeId, Kind = ImportWebhookUrl.KindTenantInPath, Url = $"/api/Workflow/Webhook/t1/{row.NewId}/{nodeId}" },
            new ImportWebhookUrl { NodeId = nodeId, Kind = ImportWebhookUrl.KindTenantFromHeader, Url = $"/api/Workflow/Webhook/{row.NewId}/{nodeId}" },
        });
    }

    [Fact]
    public async Task ImportClearsMailboxAgentScheduleItemAndRewritesProjectIdentityAsync()
    {
        _reader.Templates.Add("welcome");
        var pinned = Node("n4", "httpRequest", new JsonObject { ["clientId"] = "c1", ["clientSecret"] = "s3cr3t" });
        pinned["pinData"] = new JsonArray(new JsonObject { ["v"] = 1 });
        var item = Item("A", [
            Node("n1", "email", new JsonObject { ["mailServerConfigurationId"] = "m1", ["mailbox_composite"] = "m1:::x" }, "trigger"),
            Node("n2", "agent", new JsonObject { ["AgentId"] = "a1" }),
            Node("n3", "schedule", new JsonObject { ["scheduleItemId"] = "s1", ["cron"] = "* * * * *" }, "trigger"),
            pinned,
            Node("n5", "sendMail", new JsonObject { ["Template"] = "welcome" }),
            Node("n6", "dataAction", new JsonObject { ["projectKey"] = "source-tenant", ["projectShortKey"] = "psk" }),
        ]);

        await Apply([item], Create("0"));

        var nodes = _created.Single().Nodes;
        nodes[0].Parameters["mailServerConfigurationId"].AsString.Should().BeEmpty();
        nodes[0].Parameters["mailbox_composite"].AsString.Should().BeEmpty();
        nodes[1].Parameters["AgentId"].AsString.Should().BeEmpty();
        nodes[2].Parameters.Contains("scheduleItemId").Should().BeFalse();
        nodes[3].PinData.Should().BeNull();
        nodes[3].Parameters.Contains("clientSecret").Should().BeFalse();
        nodes[4].Parameters["EmailTemplate"].AsString.Should().Be("welcome_t1");
        nodes[5].Parameters["projectKey"].AsString.Should().Be("t1");
        nodes[5].Parameters.Contains("projectShortKey").Should().BeFalse();
    }

    [Fact]
    public async Task EveryCreateRunsInTheRequestersContextAsync()
    {
        BlocksContext? seen = null;
        _repo.Setup(r => r.CreateWorkflowAsync(It.IsAny<WorkflowEntity>())).Callback(() => seen = BlocksContext.GetContext()).Returns(Task.CompletedTask);

        await Apply([Simple("A")], Create("0"));

        seen!.TenantId.Should().Be("t1");
        seen.UserId.Should().Be("u1");
        seen.Roles.Should().Contain("admin");
    }
}
