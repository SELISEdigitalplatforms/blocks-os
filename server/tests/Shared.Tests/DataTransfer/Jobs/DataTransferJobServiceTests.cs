using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using FluentAssertions;
using Moq;
using static Shared.Tests.DataTransfer.Jobs.JobTestSupport;

namespace Shared.Tests.DataTransfer.Jobs;

public sealed class DataTransferJobServiceTests : IDisposable
{
    private readonly FakeJobStore _store = new();
    private readonly Mock<IMessageClient> _bus = new();
    private readonly List<ConsumerMessage<DataTransferJobMessage>> _sent = [];

    public DataTransferJobServiceTests()
    {
        SetContext();
        _bus.Setup(b => b.SendToConsumerAsync(It.IsAny<ConsumerMessage<DataTransferJobMessage>>()))
            .Callback<ConsumerMessage<DataTransferJobMessage>>(_sent.Add)
            .Returns(Task.CompletedTask);
    }

    public void Dispose() => BlocksContext.ClearContext();

    private DataTransferJobService Sut() => new(_store, _bus.Object, TestAreas(), Time());

    [Fact]
    public async Task StartExport_inserts_a_queued_row_from_the_context_and_sends_only_the_job_id()
    {
        var started = await Sut().StartExportAsync(new StartExportJob(TransferAreas.Scheduler, Parameters(), 2), default);

        started.Status.Should().Be(TransferStatuses.Queued);
        var row = _store.Rows[started.JobId];
        row.TenantId.Should().Be(TenantKey);
        row.UserId.Should().Be(User);
        row.OriginalTenantId.Should().Be("root-tenant");
        row.OrganizationId.Should().Be("org-1");
        row.Kind.Should().Be(TransferKinds.Export);
        row.Status.Should().Be(TransferStatuses.Queued);
        row.ParametersJson.Should().Be("""{"itemIds":["a","b"]}""");
        row.RequestedCount.Should().Be(2);
        row.CreatedAt.Should().Be(Now);

        _sent.Should().ContainSingle();
        _sent[0].ConsumerName.Should().Be("blocks_logic_data_transfer_listener");
        _sent[0].Payload.JobId.Should().Be(started.JobId);
        typeof(DataTransferJobMessage).GetProperties().Select(p => p.Name).Should().Equal("JobId");
    }

    [Fact]
    public async Task StartImport_stores_the_file_its_hash_and_the_choices_never_the_items()
    {
        var started = await Sut().StartImportAsync(new StartImportJob(TransferAreas.Workflow, "blocks.workflow",
            "file-9", "hash-9", [new ImportRowChoice { Key = "a", Action = ImportRowChoice.ActionCreate }]), default);

        var row = _store.Rows[started.JobId];
        row.Kind.Should().Be(TransferKinds.Import);
        row.ImportFormat.Should().Be("blocks.workflow");
        row.ImportFileId.Should().Be("file-9");
        row.ContentHash.Should().Be("hash-9");
        JsonNode.Parse(row.ImportChoicesJson!)!.AsArray()[0]!["action"]!.GetValue<string>().Should().Be("create");
    }

    [Fact]
    public async Task A_job_goes_to_its_areas_queue()
    {
        await Sut().StartExportAsync(new StartExportJob(OtherArea, [], null), default);

        _sent.Single().ConsumerName.Should().Be(OtherQueue);
    }

    [Fact]
    public async Task Each_start_is_a_new_job()
    {
        var a = await Sut().StartExportAsync(new StartExportJob(TransferAreas.Scheduler, [], null), default);
        var b = await Sut().StartExportAsync(new StartExportJob(TransferAreas.Scheduler, [], null), default);

        a.JobId.Should().NotBe(b.JobId);
        _store.Rows.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_queue_failure_marks_the_row_failed_and_rethrows()
    {
        _bus.Setup(b => b.SendToConsumerAsync(It.IsAny<ConsumerMessage<DataTransferJobMessage>>())).ThrowsAsync(new TimeoutException("bus down"));

        var act = () => Sut().StartImportAsync(new StartImportJob(TransferAreas.Workflow, "f", "file-1", "h", []), default);

        await act.Should().ThrowAsync<TimeoutException>();
        var row = _store.Rows.Values.Single();
        row.Status.Should().Be(TransferStatuses.Failed);
        row.ReasonCode.Should().Be(DataTransferCodes.QueueFailed);
        row.FinishedAt.Should().Be(Now);
    }

    [Fact]
    public async Task An_unknown_area_or_a_missing_user_is_refused_before_anything_is_written()
    {
        await Sut().Invoking(s => s.StartExportAsync(new StartExportJob("proxy", [], null), default)).Should().ThrowAsync<ArgumentException>();

        SetContext(authenticated: false);
        var export = await Sut().Invoking(s => s.StartExportAsync(new StartExportJob(TransferAreas.Scheduler, [], null), default)).Should().ThrowAsync<DataTransferException>();
        var import = await Sut().Invoking(s => s.StartImportAsync(new StartImportJob(TransferAreas.Workflow, "f", "file-1", "h", []), default)).Should().ThrowAsync<DataTransferException>();
        (export.Which.Code, export.Which.Status).Should().Be((DataTransferCodes.UserRequired, 403));
        (import.Which.Code, import.Which.Status).Should().Be((DataTransferCodes.UserRequired, 403));

        _store.Rows.Should().BeEmpty();
        _sent.Should().BeEmpty();
    }
}
