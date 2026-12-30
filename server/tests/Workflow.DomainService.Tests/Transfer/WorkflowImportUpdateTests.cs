using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Workflow.DomainService.Dtos;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using Workflow.DomainService.Transfer;
using static Workflow.DomainService.Tests.Transfer.TransferTestKit;

namespace Workflow.DomainService.Tests.Transfer;

/// <summary>
/// Update mode (spec #284 revision 6.12): an item matches only a workflow of this project with its id (a project importing
/// its own export); the hash decides same or changed; an update keeps the id, step ids and creation and republishes.
/// </summary>
public sealed class WorkflowImportUpdateTests : IDisposable
{
    private const string Id = "w1";
    private readonly FakeTargetReader _reader = new();
    private readonly Mock<IWorkflowRepository> _repo = new(MockBehavior.Strict);
    private readonly Mock<IWorkflowService> _publisher = new(MockBehavior.Strict);
    private readonly List<WorkflowEntity> _created = [];
    private readonly List<WorkflowEntity> _updated = [];
    private WorkflowEntity _existing;

    public WorkflowImportUpdateTests()
    {
        SetContext("t1", "u1", "admin");
        _existing = Existing(Original());
        _repo.Setup(r => r.GetVisibleWorkflowIdsAsync("t1", It.IsAny<IReadOnlyCollection<string>?>(), null))
            .ReturnsAsync((string _, IReadOnlyCollection<string>? ids, bool? _) => (ids ?? []).Where(i => i == Id).ToList());
        _repo.Setup(r => r.GetWorkflowForViewAsync("t1", Id)).ReturnsAsync(() => Clone(_existing));
        _repo.Setup(r => r.GetWorkflowAsync("t1", Id)).ReturnsAsync(() => Clone(_existing));
        _repo.Setup(r => r.CreateWorkflowAsync(It.IsAny<WorkflowEntity>())).Callback((WorkflowEntity w) => _created.Add(w)).Returns(Task.CompletedTask);
        _repo.Setup(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>())).Callback((WorkflowEntity w) => _updated.Add(w)).Returns(Task.CompletedTask);
    }

    public void Dispose() => BlocksContext.ClearContext();

    // The workflow as exported from this project: its own id and step ids.
    private static JsonObject Original() => Item("Flow",
        [Node("n1", "manual", new JsonObject { ["x"] = 1 }, "trigger"), Node("n2", "http", new JsonObject { ["url"] = "https://a.example" })],
        [Edge("n1", "n2")], sourceId: Id);

    private static WorkflowEntity Existing(JsonObject item)
    {
        var workflow = WorkflowImportBuilder.Build(item, Id, new WorkflowSettings(), "t1", "creator", Now.UtcDateTime.AddDays(-3), keepStepIds: true);
        workflow.CreatedBy = "creator";
        return workflow;
    }

    private static WorkflowEntity Clone(WorkflowEntity w) =>
        MongoDB.Bson.Serialization.BsonSerializer.Deserialize<WorkflowEntity>(MongoDB.Bson.BsonExtensionMethods.ToBson(w));

    private WorkflowImportPreviewService Preview() =>
        new(new WorkflowImportFieldRules(_reader, Helper()), new WorkflowImportMatcher(_repo.Object, Helper(), new FixedTime(Now)));

    private WorkflowImportApplyHandler Handler() =>
        new(new WorkflowImportFieldRules(_reader, Helper()), Helper(), _repo.Object, new FixedTime(Now), Mock.Of<ILogger<WorkflowImportApplyHandler>>(), _publisher.Object);

    private async Task<PreviewRow> PreviewOne(JsonObject item, bool samePlace = true)
    {
        var preview = await Preview().PreviewAsync(new TransferImportInput(new UnwrappedEnvelope { Items = [item] }, samePlace), CancellationToken.None);
        preview.Mode.Should().Be(ImportModes.CreateOrUpdate);
        return preview.Rows.Single();
    }

    private Task<ImportResult> Apply(JsonObject item, string action, string? hash, bool samePlace = true) =>
        Handler().ApplyAsync(new TransferImportContext("job-1", TransferAreas.Workflow, WorkflowTransferFormat.Name, [item], [], 1,
            [new ImportRowChoice { Key = "0", Action = action, CurrentHash = hash }], samePlace), CancellationToken.None);

    [Fact]
    public async Task OwnWorkflowIdFromAnotherPlaceIsNewAsync()
    {
        var row = await PreviewOne(Original(), samePlace: false);

        row.Status.Should().Be(PreviewRow.StatusNew);
        row.TargetId.Should().BeNull();
    }

    [Fact]
    public async Task AnUpdateOfAFileFromAnotherPlaceIsRefusedInTheJobAsync()
    {
        var hash = (await PreviewOne(Original())).CurrentHash;

        var result = await Apply(Original(), ImportRowChoice.ActionUpdate, hash, samePlace: false);

        result.Rows.Single().ReasonCode.Should().Be(DataTransferCodes.ChoiceNotAllowed);
        _updated.Should().BeEmpty();
    }

    [Fact]
    public async Task OwnExportUnchangedIsSameWithNoChangesAsync()
    {
        var row = await PreviewOne(Original());

        row.Status.Should().Be(PreviewRow.StatusSame);
        row.TargetId.Should().Be(Id);
        row.CurrentHash.Should().MatchRegex("^[0-9a-f]{64}$");
        row.Changes.Should().BeEmpty();
        row.Current.Should().NotBeNull();
        row.Incoming.Should().NotBeNull();
    }

    [Fact]
    public async Task EditedOwnExportIsChangedAndListsEachChangeByStepIdAsync()
    {
        var item = Original();
        item["name"] = "Flow 2";
        item["nodes"]![1]!["parameters"]!["url"] = "https://b.example";
        ((JsonArray)item["nodes"]!).Add(Node("n3", "http"));

        var row = await PreviewOne(item);

        row.Status.Should().Be(PreviewRow.StatusChanged);
        row.Changes.Select(c => c.Field).Should().Contain(["name", "nodes[n2].parameters.url", "nodes[n3]"]);
        row.Changes.Single(c => c.Field == "nodes[n2].parameters.url").Mine!.GetValue<string>().Should().Be("https://a.example");
    }

    [Fact]
    public async Task AWorkflowOfAnotherProjectOrHiddenIsNewAndCreatedWithANewIdAsync()
    {
        var item = Original();
        item["sourceId"] = "elsewhere";
        (await PreviewOne(item)).Status.Should().Be(PreviewRow.StatusNew);

        var result = await Apply(item, ImportRowChoice.ActionCreate, null);

        result.Rows[0].Outcome.Should().Be(ImportResultRow.OutcomeCreated);
        _created.Single().ItemId.Should().NotBe("elsewhere").And.NotBe(Id);
        _created.Single().Nodes.Select(n => n.Id).Should().NotContain(["n1", "n2"]);
    }

    [Fact]
    public async Task UpdateKeepsIdStepIdsAndCreationAndLeavesAnUnpublishedWorkflowUnpublishedAsync()
    {
        var item = Original();
        item["nodes"]![1]!["parameters"]!["url"] = "https://b.example";
        var row = await PreviewOne(item);

        var result = await Apply(item, ImportRowChoice.ActionUpdate, row.CurrentHash);

        result.Updated.Should().Be(1);
        result.Rows[0].Outcome.Should().Be(ImportResultRow.OutcomeUpdated);
        result.Rows[0].NewId.Should().Be(Id);
        var saved = _updated.Single();
        saved.ItemId.Should().Be(Id);
        saved.Nodes.Select(n => n.Id).Should().Equal("n1", "n2");
        saved.Edges.Single().Source.Should().Be("n1");
        saved.Nodes[1].Parameters["url"].AsString.Should().Be("https://b.example");
        saved.CreatedBy.Should().Be("creator");
        saved.IsPublished.Should().BeFalse();
        _created.Should().BeEmpty();
        _publisher.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpdateOfAPublishedWorkflowPublishesANewVersionAsync()
    {
        _existing.IsPublished = true;
        var item = Original();
        item["name"] = "Flow 2";
        var row = await PreviewOne(item);
        _publisher.Setup(p => p.PublishNewVersionAsync("t1", It.Is<WorkflowPublishNewVersionRequestDto>(d => d.WorkflowId == Id && d.Name.StartsWith("Imported "))))
            .ReturnsAsync(new BaseMutationResponse { IsSuccess = true, ItemId = Id });

        var result = await Apply(item, ImportRowChoice.ActionUpdate, row.CurrentHash);

        result.Rows[0].Outcome.Should().Be(ImportResultRow.OutcomeUpdated);
        result.Rows[0].ReasonCode.Should().BeNull();
        _updated.Single().IsPublished.Should().BeTrue();
        _publisher.VerifyAll();
    }

    [Fact]
    public async Task AFailedPublishKeepsTheUpdateAndSaysPublishFailedAsync()
    {
        _existing.IsPublished = true;
        var item = Original();
        item["name"] = "Flow 2";
        var row = await PreviewOne(item);
        _publisher.Setup(p => p.PublishNewVersionAsync("t1", It.IsAny<WorkflowPublishNewVersionRequestDto>()))
            .ReturnsAsync(new BaseMutationResponse { IsSuccess = false });

        var result = await Apply(item, ImportRowChoice.ActionUpdate, row.CurrentHash);

        result.Rows[0].Outcome.Should().Be(ImportResultRow.OutcomeUpdated);
        result.Rows[0].ReasonCode.Should().Be(WorkflowTransferCodes.PublishFailed);
        _updated.Should().ContainSingle();
    }

    [Fact]
    public async Task AWorkflowChangedSinceThePreviewIsNotUpdatedAsync()
    {
        var item = Original();
        item["name"] = "Flow 2";
        var row = await PreviewOne(item);
        _existing = Existing(Item("Edited here", [Node("n1", "manual", category: "trigger")], sourceId: Id));

        var result = await Apply(item, ImportRowChoice.ActionUpdate, row.CurrentHash);

        result.Rows[0].Outcome.Should().Be(ImportResultRow.OutcomeFailed);
        result.Rows[0].ReasonCode.Should().Be(DataTransferCodes.TargetChanged);
        _updated.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateIsRefusedOnAMatchedRowAndCopyMakesANewWorkflowAsync()
    {
        var refused = await Apply(Original(), ImportRowChoice.ActionCreate, null);
        refused.Rows[0].ReasonCode.Should().Be(DataTransferCodes.ChoiceNotAllowed);

        var copied = await Apply(Original(), ImportRowChoice.ActionCopy, null);
        copied.Rows[0].Outcome.Should().Be(ImportResultRow.OutcomeCreated);
        _created.Single().ItemId.Should().NotBe(Id);
        _updated.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateIsRefusedOnANewRowAsync()
    {
        var item = Original();
        item["sourceId"] = "elsewhere";

        var result = await Apply(item, ImportRowChoice.ActionUpdate, null);

        result.Rows[0].ReasonCode.Should().Be(DataTransferCodes.ChoiceNotAllowed);
        _updated.Should().BeEmpty();
    }
}
