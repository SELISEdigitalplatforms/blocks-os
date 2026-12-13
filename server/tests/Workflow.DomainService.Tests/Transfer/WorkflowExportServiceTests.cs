using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using FluentAssertions;
using Moq;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Transfer;

namespace Workflow.DomainService.Tests.Transfer;

/// <summary>Starting an export (spec #284 6.3, request part): the selection, limits, visibility, and the job parameters.</summary>
public sealed class WorkflowExportServiceTests : IDisposable
{
    private readonly Mock<IWorkflowRepository> _repo = new(MockBehavior.Strict);
    private readonly Mock<IDataTransferJobService> _jobs = new(MockBehavior.Strict);
    private static readonly string[] _hidden = ["w2"];
    private StartExportJob? _started;

    public WorkflowExportServiceTests()
    {
        TransferTestKit.SetContext("t1");
        _jobs.Setup(j => j.StartExportAsync(It.IsAny<StartExportJob>(), It.IsAny<CancellationToken>()))
            .Callback((StartExportJob job, CancellationToken _) => _started = job)
            .ReturnsAsync(new DataTransferJobStarted("job-1", "queued"));
    }

    public void Dispose() => BlocksContext.ClearContext();

    private WorkflowExportService Service(int maxItems = 200) => new(_repo.Object, _jobs.Object, TransferTestKit.Helper(maxItems));

    [Fact]
    public async Task IdsAllVisibleStartsJobWithIdsAsync()
    {
        _repo.Setup(r => r.GetVisibleWorkflowIdsAsync("t1", It.IsAny<IReadOnlyCollection<string>>(), null)).ReturnsAsync(["w1", "w2"]);

        var started = await Service().StartAsync(new WorkflowExportRequest { WorkflowIds = ["w1", "w2"] }, CancellationToken.None);

        started.Should().Be(new WorkflowExportStarted("job-1", "queued", 2));
        _started!.Area.Should().Be(TransferAreas.Workflow);
        _started.RequestedCount.Should().Be(2);
        _started.Parameters["workflowIds"]!.AsArray().Select(i => i!.GetValue<string>()).Should().Equal("w1", "w2");
    }

    [Fact]
    public async Task AllCountsVisibleStartsJobWithAllAsync()
    {
        _repo.Setup(r => r.GetWorkflowsCountAsync("t1", null, null, null, null)).ReturnsAsync(3);

        var started = await Service().StartAsync(new WorkflowExportRequest { All = true }, CancellationToken.None);

        started.ItemCount.Should().Be(3);
        _started!.Parameters["all"]!.GetValue<bool>().Should().BeTrue();
    }

    public static TheoryData<WorkflowExportRequest?> BadSelections() => new()
    {
        null,
        new WorkflowExportRequest(),
        new WorkflowExportRequest { All = true, WorkflowIds = ["w1"] },
        new WorkflowExportRequest { WorkflowIds = [] },
        new WorkflowExportRequest { WorkflowIds = ["w1", "w1"] },
        new WorkflowExportRequest { WorkflowIds = [" "] },
    };

    [Theory]
    [MemberData(nameof(BadSelections))]
    public async Task BadSelectionIsRejectedWithoutReadsAsync(WorkflowExportRequest? request)
    {
        var act = () => Service().StartAsync(request, CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        ex.Code.Should().Be(WorkflowTransferCodes.ExportSelectionInvalid);
        ex.Status.Should().Be(400);
        _started.Should().BeNull();
    }

    [Fact]
    public async Task HiddenOrMissingIdsAre404WithTheIdsAsync()
    {
        _repo.Setup(r => r.GetVisibleWorkflowIdsAsync("t1", It.IsAny<IReadOnlyCollection<string>>(), null)).ReturnsAsync(["w1"]);

        var act = () => Service().StartAsync(new WorkflowExportRequest { WorkflowIds = ["w1", "w2"] }, CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        ex.Code.Should().Be(WorkflowTransferCodes.WorkflowNotFound);
        ex.Status.Should().Be(404);
        ex.Values!["ids"].Should().BeEquivalentTo(_hidden);
        _started.Should().BeNull();
    }

    [Fact]
    public async Task TooManyIdsAreRejectedBeforeReadsAsync()
    {
        var act = () => Service(maxItems: 1).StartAsync(new WorkflowExportRequest { WorkflowIds = ["w1", "w2"] }, CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        ex.Code.Should().Be(DataTransferCodes.ExportTooManyItems);
        ex.Values!["count"].Should().Be(2);
        ex.Values["max"].Should().Be(1);
    }

    [Fact]
    public async Task AllWithNothingVisibleIsNoItemsAsync()
    {
        _repo.Setup(r => r.GetWorkflowsCountAsync("t1", null, null, null, null)).ReturnsAsync(0);

        var act = () => Service().StartAsync(new WorkflowExportRequest { All = true }, CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ExportNoItems);
    }

    [Fact]
    public async Task AllOverTheLimitIsTooManyAsync()
    {
        _repo.Setup(r => r.GetWorkflowsCountAsync("t1", null, null, null, null)).ReturnsAsync(201);

        var act = () => Service().StartAsync(new WorkflowExportRequest { All = true }, CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ExportTooManyItems);
        _started.Should().BeNull();
    }
}
