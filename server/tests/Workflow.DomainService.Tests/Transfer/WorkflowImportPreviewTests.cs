using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using FluentAssertions;
using Moq;
using Workflow.DomainService.Transfer;
using static Workflow.DomainService.Tests.Transfer.TransferTestKit;

namespace Workflow.DomainService.Tests.Transfer;

/// <summary>The preview and its field rules (spec #284 6.5, 6.6): rows, warnings, requirements and fields; never writes.</summary>
public sealed class WorkflowImportPreviewTests
{
    private readonly FakeTargetReader _reader = new();
    private readonly Mock<IDataTransferJobService> _jobs = new(MockBehavior.Strict);

    private WorkflowImportPreviewService Service(int maxItems = 200) =>
        new(Helper(maxItems), new WorkflowImportFieldRules(_reader, Helper(maxItems)), _jobs.Object);

    private async Task<PreviewRow> RowOfAsync(JsonObject item, params MaskedValue[] masked) =>
        (await Service().PreviewAsync(new ImportPreviewRequest<JsonObject> { Items = [item], MaskedValues = masked }, CancellationToken.None).ConfigureAwait(false)).Rows.Single();

    private static JsonObject One(string type, JsonObject parameters, string category = "action") => Item("A", [Node("n1", type, parameters, category)]);

    [Fact]
    public async Task CleanItemIsNewWithNoWarningsAndNothingIsWrittenAsync()
    {
        var row = await RowOfAsync(One("httpRequest", new JsonObject { ["url"] = "https://api.example.com/orders" }));

        row.Key.Should().Be("0");
        row.Name.Should().Be("A");
        row.Status.Should().Be(PreviewRow.StatusNew);
        row.Warnings.Should().BeEmpty();
        _jobs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task InvalidItemsAreBlockedAsync()
    {
        var noName = Item(" ", [Node("n1", "manual", category: "trigger")]);
        var badNode = Item("C", [new JsonObject { ["id"] = "x" }]);
        var noSettings = Item("D", [Node("n1", "manual", category: "trigger")]);
        noSettings["settings"] = "x";

        var preview = await Service().PreviewAsync(new ImportPreviewRequest<JsonObject> { Items = [noName, badNode, noSettings] }, CancellationToken.None);

        preview.Rows.Should().OnlyContain(r => r.Status == PreviewRow.StatusBlocked && r.ReasonCode == WorkflowTransferCodes.InvalidItem);
    }

    [Fact]
    public async Task AnEmptyWorkflowIsNewNotBlockedAsync()
    {
        var row = await RowOfAsync(Item("Empty", []));

        row.Status.Should().Be(PreviewRow.StatusNew);
        row.ReasonCode.Should().BeNull();
        row.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task DroppedNodesAndEdgesAreCountedAsync()
    {
        var item = Item("A", [Node("n1", "manual", category: "trigger"), new JsonObject { ["id"] = "bad" }], [Edge("n1", "missing")]);

        var row = await RowOfAsync(item);

        row.Warning(WorkflowTransferCodes.NodesDropped)!.Values!["count"]!.GetValue<int>().Should().Be(1);
        row.Warning(WorkflowTransferCodes.EdgesDropped)!.Values!["count"]!.GetValue<int>().Should().Be(1);
    }

    [Fact]
    public async Task MaskedAndClearedValuesAreWarnedAsync()
    {
        var row = await RowOfAsync(One("manual", [], "trigger"),
            new MaskedValue { ItemKey = "0", Field = "nodes[n1].parameters.headers.Authorization", Kind = MaskedValue.KindMasked },
            new MaskedValue { ItemKey = "0", Field = "description", Kind = MaskedValue.KindCleared },
            new MaskedValue { ItemKey = "1", Field = "description", Kind = MaskedValue.KindCleared });

        row.Warning(DataTransferCodes.ValueMasked, "nodes[n1].parameters.headers.Authorization").Should().NotBeNull();
        row.Warning(DataTransferCodes.ValueCleared, "description").Should().NotBeNull();
        row.Warnings.Should().HaveCount(2);
    }

    [Fact]
    public async Task SameNameIsWarnedWithTheCountAsync()
    {
        _reader.NameCounts["A"] = 2;

        var row = await RowOfAsync(One("manual", [], "trigger"));

        row.Warning(DataTransferCodes.SameNameExists, "name")!.Values!["count"]!.GetValue<int>().Should().Be(2);
    }

    [Fact]
    public async Task SecretReferencesAreRequiredAndMissingOnesWarnedAsync()
    {
        // The helper's secret service is a loose mock: every name is missing.
        var row = await RowOfAsync(One("httpRequest", new JsonObject { ["headers"] = new JsonObject { ["Authorization"] = "Bearer {{$VAR.apiToken}}" } }));

        row.Requires.Should().ContainSingle(r => r.Kind == PreviewRequirement.KindSecret && r.Name == "apiToken" && r.Exists == false);
        row.Warning(DataTransferCodes.SecretMissing)!.Values!["name"]!.GetValue<string>().Should().Be("apiToken");
        row.Warning(DataTransferCodes.LiteralCredential).Should().BeNull();
    }

    [Fact]
    public async Task LiteralCredentialsAreWarnedExternalUrlsAreNotAsync()
    {
        var row = await RowOfAsync(One("httpRequest", new JsonObject
        {
            ["url"] = "https://user:pa55word@api.example.com",
            ["headers"] = new JsonObject { ["Authorization"] = "Bearer abcdef123456789" },
        }));

        row.Warning(DataTransferCodes.LiteralCredential, "nodes[n1].parameters.url").Should().NotBeNull();
        row.Warning(DataTransferCodes.LiteralCredential, "nodes[n1].parameters.headers.Authorization").Should().NotBeNull();
        row.Field("nodes[n1].parameters.url")!.Warning!.Code.Should().Be(DataTransferCodes.LiteralCredential);
        row.Warnings.Should().OnlyContain(w => w.Code == DataTransferCodes.LiteralCredential);
    }

    [Fact]
    public async Task AlertTargetKeptWhenInFileOrVisibleElseClearedAsync()
    {
        _reader.AlertTargets.Add("visible-target");
        var errorFlow = Item("Errors", [ErrorTrigger()], sourceId: "in-file");
        var toFile = Item("A", [Node("n1", "manual", category: "trigger")], settings: Alert("in-file"));
        var toVisible = Item("B", [Node("n1", "manual", category: "trigger")], settings: Alert("visible-target"));
        var toNothing = Item("C", [Node("n1", "manual", category: "trigger")], settings: Alert("gone"));

        var rows = (await Service().PreviewAsync(new ImportPreviewRequest<JsonObject> { Items = [errorFlow, toFile, toVisible, toNothing] }, CancellationToken.None)).Rows;

        rows[1].Warning(WorkflowTransferCodes.AlertTargetCleared).Should().BeNull();
        rows[2].Warning(WorkflowTransferCodes.AlertTargetCleared).Should().BeNull();
        rows[3].Warning(WorkflowTransferCodes.AlertTargetCleared, "settings.alert.workflowId").Should().NotBeNull();
    }

    [Fact]
    public async Task MailboxAndAgentAreWarnedAsClearedAsync()
    {
        var item = Item("A", [
            Node("n1", "email", new JsonObject { ["mailServerConfigurationId"] = "m1" }, "trigger"),
            Node("n2", "agent", new JsonObject { ["AgentId"] = "a1", ["WidgetId"] = "" }),
        ]);

        var row = await RowOfAsync(item);

        row.Warning(WorkflowTransferCodes.MailboxCleared, "nodes[n1].parameters.mailServerConfigurationId").Should().NotBeNull();
        row.Warning(WorkflowTransferCodes.AgentCleared, "nodes[n2].parameters.AgentId").Should().NotBeNull();
        row.Warning(WorkflowTransferCodes.AgentCleared, "nodes[n2].parameters.WidgetId").Should().BeNull();
    }

    [Fact]
    public async Task MustExistReferencesAreRequiredAndMissingOnesWarnedAsync()
    {
        _reader.Functions["f1"] = ["GET /orders"];
        _reader.Proxies.Add("p1");
        var item = Item("A", [
            Node("n1", "function", new JsonObject { ["functionId"] = "f1", ["route"] = "get /orders" }),
            Node("n2", "function", new JsonObject { ["functionId"] = "f9", ["route"] = "GET /x" }),
            Node("n3", "proxy", new JsonObject { ["proxyId"] = "p1", ["slug"] = "nope" }),
            Node("n4", "blocksEvent", new JsonObject { ["eventName"] = "{{ $json.event }}" }, "trigger"),
        ]);

        var row = await RowOfAsync(item);

        row.Field("nodes[n1].parameters.functionId")!.Warning.Should().BeNull();
        row.Field("nodes[n1].parameters.route")!.Warning.Should().BeNull();
        row.Field("nodes[n1].parameters.functionId")!.Options!.Select(o => o.Value!.GetValue<string>()).Should().Equal("f1");
        row.Field("nodes[n1].parameters.route")!.Options!.Select(o => o.Value!.GetValue<string>()).Should().Equal("GET /orders");
        var missing = row.Warning(DataTransferCodes.ReferenceMissing, "nodes[n2].parameters.functionId")!;
        missing.Values!["kind"]!.GetValue<string>().Should().Be("function");
        missing.Values["name"]!.GetValue<string>().Should().Be("f9");
        row.Warning(DataTransferCodes.ReferenceMissing, "nodes[n3].parameters.slug")!.Values!["kind"]!.GetValue<string>().Should().Be("proxy");
        row.Field("nodes[n3].parameters.proxyId")!.TargetValue!.GetValue<string>().Should().Be("p1");
        row.Field("nodes[n4].parameters.eventName")!.Warning.Should().BeNull();
        row.Requires.Should().Contain(r => r.Kind == "function" && r.Name == "f9" && r.Exists == false)
            .And.Contain(r => r.Kind == "function" && r.Name == "f1" && r.Exists == true)
            .And.Contain(r => r.Kind == "proxy" && r.Name == "nope" && r.Exists == false);
        row.Status.Should().Be(PreviewRow.StatusNew);
    }

    [Fact]
    public async Task OtherReferencesDoNotFitAsWarningsAsync()
    {
        _reader.Templates.Add("welcome");
        var item = Item("A", [
            Node("n1", "sendMail", new JsonObject { ["Template"] = "invoice" }),
            Node("n2", "httpRequest", new JsonObject { ["clientId"] = "c9" }),
            Node("n3", "webhook", new JsonObject { ["roles"] = new JsonObject { ["values"] = new JsonArray("admin", "{{x}}") } }, "trigger"),
        ]);
        item["organizationId"] = "org-x";

        var row = await RowOfAsync(item);

        row.Warning(DataTransferCodes.ValueDoesNotFit, "nodes[n1].parameters.Template")!.Values!["name"]!.GetValue<string>().Should().Be("invoice");
        row.Warning(DataTransferCodes.ValueDoesNotFit, "nodes[n2].parameters.clientId").Should().NotBeNull();
        row.Warning(DataTransferCodes.ValueDoesNotFit, "nodes[n3].parameters.roles")!.Values!["name"]!.GetValue<string>().Should().Be("admin");
        row.Warning(DataTransferCodes.ValueDoesNotFit, "organizationId").Should().NotBeNull();
        row.Field("organizationId")!.Options!.Select(o => o.Value!.GetValue<string>()).Should().Contain("default");
        row.Warnings.Should().NotContain(w => w.Code == DataTransferCodes.ReferenceMissing);
    }

    [Fact]
    public async Task ReferenceLookupsAreBatchedOnePerKindAsync()
    {
        var items = Enumerable.Range(0, 5).Select(i => Item($"W{i}", [Node("n1", "proxy", new JsonObject { ["proxyId"] = $"p{i}" })])).ToList();

        await Service().PreviewAsync(new ImportPreviewRequest<JsonObject> { Items = items }, CancellationToken.None);

        _reader.Calls.Count(c => c == nameof(FakeTargetReader.ExistingProxiesAsync)).Should().Be(1);
        _reader.Calls.Count(c => c == nameof(FakeTargetReader.WorkflowNamesCountAsync)).Should().Be(1);
    }

    [Fact]
    public async Task NoItemsAndTooManyItemsAreRejectedAsync()
    {
        var none = () => Service().PreviewAsync(new ImportPreviewRequest<JsonObject>(), CancellationToken.None);
        var many = () => Service(maxItems: 1).PreviewAsync(new ImportPreviewRequest<JsonObject> { Items = [One("manual", [], "trigger"), One("manual", [], "trigger")] }, CancellationToken.None);

        (await none.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.NoItems);
        (await many.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.TooManyItems);
    }

    [Fact]
    public async Task StartApplyUnknownOrRepeatedKeyIsInvalidChoicesAndQueuesNothingAsync()
    {
        var item = One("manual", [], "trigger");
        foreach (var rows in new[]
        {
            new[] { new ImportRowChoice { Key = "5", Action = ImportRowChoice.ActionCreate } },
            [new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionCreate }, new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionSkip }],
        })
        {
            var act = () => Service().StartApplyAsync(new ImportApplyRequest<JsonObject> { Items = [item], Rows = rows }, CancellationToken.None);
            (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.InvalidChoices);
        }

        _jobs.VerifyNoOtherCalls();
        _reader.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task StartApplyValidChoicesQueuesTheImportJobAsync()
    {
        StartImportJob? queued = null;
        _jobs.Setup(j => j.StartImportAsync(It.IsAny<StartImportJob>(), It.IsAny<CancellationToken>()))
            .Callback((StartImportJob job, CancellationToken _) => queued = job)
            .ReturnsAsync(new DataTransferJobStarted("job-2", "queued"));
        var request = new ImportApplyRequest<JsonObject> { Items = [One("manual", [], "trigger")], SourceVersion = 1, Rows = [new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionCreate }] };

        var started = await Service().StartApplyAsync(request, CancellationToken.None);

        started.Should().Be(new WorkflowImportStarted("job-2", "queued", 1));
        queued!.Area.Should().Be(TransferAreas.Workflow);
        queued.Format.Should().Be(WorkflowTransferFormat.Name);
        queued.Items.Should().HaveCount(1);
        queued.Rows.Should().ContainSingle(r => r.Key == "0");
        _reader.Calls.Should().BeEmpty();
    }
}
