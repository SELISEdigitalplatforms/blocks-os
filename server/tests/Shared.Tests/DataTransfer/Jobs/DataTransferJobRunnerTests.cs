using Blocks.DataTransfer.Areas;
using System.Text.Json;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Notifications;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using static Shared.Tests.DataTransfer.Jobs.JobTestSupport;

namespace Shared.Tests.DataTransfer.Jobs;

public sealed class DataTransferJobRunnerTests : IDisposable
{
    private readonly FakeJobStore _store = new();
    private readonly Mock<ITransferFileStore> _files = new();
    private readonly Mock<IBuiltInNotificationSender> _notify = new();
    private readonly List<BuiltInPayloadNotification> _sent = [];
    private readonly FakeExportHandler _export = new(TransferAreas.Scheduler);
    private readonly FakeImportHandler _import = new(TransferAreas.Workflow);
    private readonly List<(long Length, byte[] Bytes, string Name, string? Folder)> _uploads = [];
    private readonly ServiceProvider _provider;

    public DataTransferJobRunnerTests()
    {
        SetContext();
        _files.Setup(f => f.SaveAsync(It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(async (Stream s, long length, string name, string? folder, CancellationToken _) =>
            {
                using var copy = new MemoryStream();
                await s.CopyToAsync(copy);
                _uploads.Add((length, copy.ToArray(), name, folder));
                return "file-9";
            });
        _files.Setup(f => f.ReadAsync("import-file", null, It.IsAny<long>(), It.IsAny<CancellationToken>())).ReturnsAsync(ImportFile);
        _notify.Setup(n => n.SendAsync(It.IsAny<BuiltInPayloadNotification>()))
            .Callback<BuiltInPayloadNotification>(_sent.Add).ReturnsAsync(true);
        _provider = new ServiceCollection()
            .AddScoped<ITransferExportHandler>(_ => _export)
            .AddScoped<ITransferImportHandler>(_ => _import)
            .BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        BlocksContext.ClearContext();
    }

    private DataTransferJobRunner Sut(IServiceProvider? scope = null, TransferAreaRegistry? areas = null) => new(
        _store, _files.Object, _notify.Object, new TransferHandlerRegistry(), areas ?? TestAreas(), DataTransferTestSupport.Helper(), scope ?? _provider, Time(),
        NullLogger<DataTransferJobRunner>.Instance);

    private static IReadOnlyDictionary<string, object?> P(BuiltInPayloadNotification n) => (IReadOnlyDictionary<string, object?>)n.Payload;

    private DataTransferJob Queued(DataTransferJob job)
    {
        job.Status = TransferStatuses.Queued;
        job.FileId = null;
        job.FileName = null;
        job.SizeInBytes = null;
        job.ItemCount = null;
        _store.Rows[job.JobId] = job;
        return job;
    }

    [Fact]
    public async Task An_export_is_saved_to_storage_and_becomes_ready_in_the_requesters_context()
    {
        Queued(Export("j1"));
        var context = BlocksContext.GetContext();

        await Sut().RunAsync("j1", default);

        var row = _store.Rows["j1"];
        row.Status.Should().Be(TransferStatuses.Ready);
        row.ReasonCode.Should().BeNull();
        row.FileId.Should().Be("file-9");
        row.FileName.Should().Be("schedules-20261203-100000.json");
        row.ContentType.Should().Be("application/json");
        row.SizeInBytes.Should().Be(5);
        row.ItemCount.Should().Be(2);
        row.StartedAt.Should().Be(Now);
        row.FinishedAt.Should().Be(Now);
        _store.Saves.Should().Equal(TransferStatuses.Running, TransferStatuses.Ready);

        _uploads.Should().ContainSingle().Which.Bytes.Should().Equal("[1,2]"u8.ToArray());
        _uploads.Single().Folder.Should().Be("Schedule", "the file goes in the area's folder");
        _export.Seen!.Parameters.ToJsonString().Should().Be("""{"itemIds":["a","b"]}""");
        _export.Seen.RequestedCount.Should().Be(2);
        _export.SeenContext.Should().BeSameAs(context, "the job runs in the context Genesis restored, unchanged");
        _export.SeenContext!.Roles.Should().Equal("admin");
        _export.SeenContext.Permissions.Should().Equal("perm-a");
    }

    [Fact]
    public async Task An_empty_export_file_is_a_normal_ready_file()
    {
        Queued(Export("j1"));
        _export.Content = [];

        await Sut().RunAsync("j1", default);

        _uploads.Single().Length.Should().Be(0);
        _store.Rows["j1"].Status.Should().Be(TransferStatuses.Ready);
        _store.Rows["j1"].SizeInBytes.Should().Be(0);
        P(_sent.Single())["status"].Should().Be(TransferStatuses.Ready);
    }

    [Fact]
    public async Task The_notification_carries_the_ids_and_its_text_and_goes_to_the_requester()
    {
        Queued(Export("j1"));

        await Sut().RunAsync("j1", default);

        var sent = _sent.Should().ContainSingle().Subject;
        sent.TenantId.Should().Be("root-tenant");
        sent.ConfigurationName.Should().Be("export-finished");
        sent.UserIds.Should().Equal(User);
        sent.OrganizationId.Should().Be("org-1");
        P(sent).Keys.Should().BeEquivalentTo(
            "jobId", "projectKey", "area", "kind", "status", "reasonCode", "fileId", "title", "description", "isSuccess");
        P(sent)["title"].Should().Be("Your export is ready");
        P(sent)["description"].Should().Be("Scheduler: the export file is ready to download.");
        P(sent)["isSuccess"].Should().Be(true);
        P(sent)["jobId"].Should().Be("j1");
        P(sent)["projectKey"].Should().Be(TenantKey);
        P(sent)["area"].Should().Be(TransferAreas.Scheduler);
        P(sent)["kind"].Should().Be(TransferKinds.Export);
        P(sent)["reasonCode"].Should().BeNull();
        P(sent)["fileId"].Should().Be("file-9");

        var audit = _store.Audits.Should().ContainSingle().Subject;
        audit["JobId"].AsString.Should().Be("j1");
        audit["Status"].AsString.Should().Be(TransferStatuses.Ready);
        audit["FileId"].AsString.Should().Be("file-9");
    }

    [Fact]
    public async Task A_handler_check_fails_the_export_with_its_code_and_leaves_no_file()
    {
        Queued(Export("j2"));
        _export.Throw = new DataTransferException("EXPORT_TOO_LARGE", StatusCodes.Status400BadRequest,
            new Dictionary<string, object?> { ["maxBytes"] = 5242880 });

        await Sut().RunAsync("j2", default);

        var row = _store.Rows["j2"];
        row.Status.Should().Be(TransferStatuses.Failed);
        row.ReasonCode.Should().Be("EXPORT_TOO_LARGE");
        row.FileId.Should().BeNull();
        _uploads.Should().BeEmpty();
        P(_sent.Single())["reasonCode"].Should().Be("EXPORT_TOO_LARGE");
        P(_sent.Single())["status"].Should().Be(TransferStatuses.Failed);
        P(_sent.Single())["title"].Should().Be("Your export failed");
        P(_sent.Single())["description"].Should().Be("Scheduler: the export file could not be made (EXPORT_TOO_LARGE).");
        P(_sent.Single())["isSuccess"].Should().Be(false);
    }

    [Fact]
    public async Task Any_other_exception_is_internal_error()
    {
        Queued(Export("j2"));
        _export.Throw = new IOException("disk said no: secret path");

        await Sut().RunAsync("j2", default);

        _store.Rows["j2"].ReasonCode.Should().Be(DataTransferCodes.InternalError);
        _store.Audits.Single()["ReasonCode"].AsString.Should().Be(DataTransferCodes.InternalError);
    }

    [Fact]
    public async Task A_failed_storage_save_is_storage_failed()
    {
        Queued(Export("j2"));
        _files.Setup(f => f.SaveAsync(It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        await Sut().RunAsync("j2", default);

        _store.Rows["j2"].Status.Should().Be(TransferStatuses.Failed);
        _store.Rows["j2"].ReasonCode.Should().Be(DataTransferCodes.StorageFailed);
        _store.Rows["j2"].FileId.Should().BeNull();
    }

    [Fact]
    public async Task No_handler_for_the_area_is_handler_missing()
    {
        Queued(Export("j3", area: OtherArea));

        await Sut().RunAsync("j3", default);

        _store.Rows["j3"].Status.Should().Be(TransferStatuses.Failed);
        _store.Rows["j3"].ReasonCode.Should().Be(DataTransferCodes.HandlerMissing);
        _sent.Should().ContainSingle();
    }

    [Fact]
    public async Task The_temp_file_is_deleted_after_success_and_failure()
    {
        var before = Directory.GetFiles(Path.GetTempPath(), "data-transfer-*").Length;
        Queued(Export("j1"));
        Queued(Export("j2"));

        await Sut().RunAsync("j1", default);
        _export.Throw = new InvalidOperationException();
        await Sut().RunAsync("j2", default);

        Directory.GetFiles(Path.GetTempPath(), "data-transfer-*").Length.Should().BeLessThanOrEqualTo(before);
    }

    [Fact]
    public async Task An_import_applies_the_stored_file_and_choices_and_becomes_done()
    {
        _store.Rows["j3"] = Import("j3");

        await Sut().RunAsync("j3", default);

        _import.Seen!.Format.Should().Be(TestArea.TestFormat);
        _import.Seen.Items.Select(i => i["name"]!.GetValue<string>()).Should().Equal("a", "b");
        _import.Seen.SourceVersion.Should().Be(1);
        _import.Seen.SamePlace.Should().BeTrue("the file comes from tenant-1 and org-1");
        _import.Seen.Rows.Select(r => r.Action).Should().Equal("create", "skip");
        var row = _store.Rows["j3"];
        row.Status.Should().Be(TransferStatuses.Done);
        var result = JsonSerializer.Deserialize<ImportResult>(row.ImportResultJson!, DataTransferJson.Options)!;
        result.Created.Should().Be(1);
        result.Skipped.Should().Be(1);
        _sent.Single().ConfigurationName.Should().Be("import-finished");
        P(_sent.Single())["status"].Should().Be(TransferStatuses.Done);
        P(_sent.Single())["title"].Should().Be("Your import finished");
        P(_sent.Single())["description"].Should().Be("Workflow: 1 created, 0 updated, 1 skipped, 0 failed.");
        P(_sent.Single())["isSuccess"].Should().Be(true);
        _store.Audits.Single()["Created"].AsInt32.Should().Be(1);
    }

    [Fact]
    public async Task An_import_of_an_area_with_secrets_drops_the_choices_when_it_ends()
    {
        _store.Rows["j3"] = Import("j3");
        var areas = new TransferAreaRegistry([new TestArea(TransferAreas.Workflow, "Workflow", secrets: ["secret"])]);

        await Sut(areas: areas).RunAsync("j3", default);

        _import.Seen!.Rows.Should().HaveCount(2, "the job still read them");
        _store.Rows["j3"].Status.Should().Be(TransferStatuses.Done);
        _store.Rows["j3"].ImportChoicesJson.Should().BeNull();
    }

    [Fact]
    public async Task An_import_of_an_area_without_secrets_keeps_its_choices()
    {
        _store.Rows["j3"] = Import("j3");

        await Sut().RunAsync("j3", default);

        _store.Rows["j3"].ImportChoicesJson.Should().NotBeNull();
    }

    [Fact]
    public async Task A_job_of_another_user_is_not_run()
    {
        Queued(Export("j1", user: "user-2"));

        await Sut().RunAsync("j1", default);

        _store.Rows["j1"].Status.Should().Be(TransferStatuses.Queued);
        _store.Saves.Should().BeEmpty();
        _sent.Should().BeEmpty();
        _export.Seen.Should().BeNull();
    }

    [Fact]
    public async Task A_failed_notification_or_audit_does_not_change_the_row()
    {
        Queued(Export("j1"));
        _notify.Setup(n => n.SendAsync(It.IsAny<BuiltInPayloadNotification>())).ThrowsAsync(new TimeoutException());
        _store.FailAudit = true;

        await Sut().RunAsync("j1", default);

        _store.Rows["j1"].Status.Should().Be(TransferStatuses.Ready);
    }

    [Fact]
    public async Task A_second_delivery_runs_the_job_again()
    {
        Queued(Export("j1"));

        await Sut().RunAsync("j1", default);
        await Sut().RunAsync("j1", default);

        _uploads.Should().HaveCount(2);
        _sent.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_file_replaced_after_the_apply_fails_the_import_file_changed()
    {
        _store.Rows["j3"] = Import("j3");
        _files.Setup(f => f.ReadAsync("import-file", null, It.IsAny<long>(), It.IsAny<CancellationToken>())).ReturnsAsync("{}"u8.ToArray());

        await Sut().RunAsync("j3", default);

        _store.Rows["j3"].Status.Should().Be(TransferStatuses.Failed);
        _store.Rows["j3"].ReasonCode.Should().Be(DataTransferCodes.FileChanged);
        _import.Seen.Should().BeNull();
    }

    [Fact]
    public async Task A_deleted_import_file_fails_the_import_with_its_code()
    {
        _store.Rows["j3"] = Import("j3");
        _files.Setup(f => f.ReadAsync("import-file", null, It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DataTransferException(DataTransferCodes.FileNotFound, StatusCodes.Status404NotFound));

        await Sut().RunAsync("j3", default);

        _store.Rows["j3"].ReasonCode.Should().Be(DataTransferCodes.FileNotFound);
        P(_sent.Single())["status"].Should().Be(TransferStatuses.Failed);
        P(_sent.Single())["title"].Should().Be("Your import failed");
        P(_sent.Single())["description"].Should().Be($"Workflow: the import could not finish ({DataTransferCodes.FileNotFound}).");
        P(_sent.Single())["isSuccess"].Should().Be(false);
    }

    [Fact]
    public async Task An_import_of_an_area_this_worker_lacks_is_handler_missing()
    {
        var job = Import("j3");
        job.Area = "unknown";
        _store.Rows["j3"] = job;

        await Sut().RunAsync("j3", default);

        _store.Rows["j3"].ReasonCode.Should().Be(DataTransferCodes.HandlerMissing);
    }
}
