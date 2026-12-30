using System.Text;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using FluentAssertions;
using Moq;
using Shared.Tests.DataTransfer.Jobs;
using static Shared.Tests.DataTransfer.Jobs.JobTestSupport;

namespace Shared.Tests.DataTransfer.Areas;

public sealed class TransferImportServiceTests : IDisposable
{
    private sealed class TestImportArea(TransferAreaKind kind = TransferAreaKind.Full, TransferRowChoice choice = TransferRowChoice.TickOnly) : TransferArea
    {
        public override string Area => "test";

        public override string Format => "blocks.test";

        public override int FormatVersion => 1;

        public override TransferAreaKind Kind => kind;

        public override TransferKeyKind KeyKind => TransferKeyKind.Name;

        public override TransferRowChoice RowChoice => choice;

        public override long MaxImportFileBytes => 1000;

        public override string? StorageFolder => "Test";
    }

    /// <summary>Item "a" is new; item "b" matches an item here whose hash is <see cref="Hash"/>.</summary>
    private sealed class Previewer : ITransferImportPreviewer
    {
        public string Hash { get; set; } = "h1";

        public TransferImportInput? Seen { get; private set; }

        public string Area => "test";

        public Task<ImportPreview> PreviewAsync(TransferImportInput input, CancellationToken ct)
        {
            Seen = input;
            return Task.FromResult(new ImportPreview
            {
                Rows =
                [
                    new PreviewRow { Key = "0", Name = "a", Status = PreviewRow.StatusNew },
                    new PreviewRow { Key = "1", Name = "b", Status = PreviewRow.StatusChanged, TargetId = "b", CurrentHash = Hash },
                ],
            });
        }
    }

    private static readonly byte[] _file = Encoding.UTF8.GetBytes(
        """{"format":"blocks.test","schemaVersion":1,"source":{"tenantId":"tenant-1","organizationId":"org-1"},"items":[{"name":"a"},{"name":"b"}]}""");

    private readonly Mock<ITransferFileStore> _files = new();
    private readonly Mock<IDataTransferJobService> _jobs = new();
    private readonly Previewer _previewer = new();
    private StartImportJob? _started;

    public TransferImportServiceTests()
    {
        SetContext();
        _files.Setup(f => f.ReadAsync("file-1", It.IsAny<string?>(), 1000, It.IsAny<CancellationToken>())).ReturnsAsync(_file);
        _jobs.Setup(j => j.StartImportAsync(It.IsAny<StartImportJob>(), It.IsAny<CancellationToken>()))
            .Callback<StartImportJob, CancellationToken>((job, _) => _started = job)
            .ReturnsAsync(new DataTransferJobStarted("job-1", TransferStatuses.Queued));
    }

    public void Dispose() => BlocksContext.ClearContext();

    private TransferImportService Sut(TransferArea? area = null) =>
        new(new TransferAreaRegistry([area ?? new TestImportArea()]), [_previewer], _files.Object, DataTransferTestSupport.Helper(), _jobs.Object);

    private static string Hash => TransferContentHash.Of(_file);

    private static async Task<DataTransferException> Refused(Func<Task> act) =>
        (await act.Should().ThrowAsync<DataTransferException>()).Which;

    [Fact]
    public async Task The_upload_goes_in_the_areas_folder()
    {
        _files.Setup(f => f.CreateUploadAsync("w.json", "Test", It.IsAny<CancellationToken>())).ReturnsAsync(new TransferUpload { FileId = "file-1" });

        (await Sut().CreateUploadAsync("test", new TransferUploadRequest { FileName = "dir/w.json", Size = 10 }, default)).FileId.Should().Be("file-1");
    }

    [Fact]
    public async Task An_upload_over_the_areas_limit_is_too_large()
    {
        var error = await Refused(() => Sut().CreateUploadAsync("test", new TransferUploadRequest { FileName = "w.json", Size = 1001 }, default));

        error.Code.Should().Be(DataTransferCodes.FileTooLarge);
        error.Status.Should().Be(413);
        _files.Verify(f => f.CreateUploadAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task An_export_only_or_unknown_area_has_no_import()
    {
        (await Refused(() => Sut(new TestImportArea(TransferAreaKind.ExportOnly)).PreviewAsync("test", new() { FileId = "file-1" }, default)))
            .Code.Should().Be(DataTransferCodes.HandlerMissing);
        (await Refused(() => Sut().PreviewAsync("other", new() { FileId = "file-1" }, default))).Status.Should().Be(404);
    }

    [Fact]
    public async Task The_preview_reads_the_file_and_returns_its_rows_and_hash()
    {
        var preview = await Sut().PreviewAsync("test", new() { FileId = "file-1", FileVersionId = "v-1" }, default);

        preview.ContentHash.Should().Be(Hash);
        preview.Items.Should().HaveCount(2);
        preview.Rows.Select(r => r.Status).Should().Equal(PreviewRow.StatusNew, PreviewRow.StatusChanged);
        preview.RowChoice.Should().Be("tickOnly");
        preview.Source!.TenantId.Should().Be("tenant-1");
        _previewer.Seen!.SamePlace.Should().BeTrue();
        _files.Verify(f => f.ReadAsync("file-1", "v-1", 1000, It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task A_file_from_another_organization_is_not_the_same_place()
    {
        BlocksContext.SetContext(BlocksContext.Create(tenantId: TenantKey, roles: [], userId: User, isAuthenticated: true, requestUri: "/",
            organizationId: "org-2", expireOn: DateTime.UtcNow.AddHours(1), email: string.Empty, permissions: [], userName: string.Empty,
            phoneNumber: string.Empty, displayName: string.Empty, oauthToken: string.Empty, originalTenantId: TenantKey));

        await Sut().PreviewAsync("test", new() { FileId = "file-1" }, default);

        _previewer.Seen!.SamePlace.Should().BeFalse();
    }

    [Fact]
    public async Task An_update_only_area_blocks_rows_with_no_match()
    {
        var preview = await Sut(new TestImportArea(TransferAreaKind.UpdateOnly)).PreviewAsync("test", new() { FileId = "file-1" }, default);

        preview.Rows[0].Status.Should().Be(PreviewRow.StatusBlocked);
        preview.Rows[0].ReasonCode.Should().Be(DataTransferCodes.NotFoundHere);
        preview.Rows[1].Status.Should().Be(PreviewRow.StatusChanged);
    }

    [Fact]
    public async Task The_apply_queues_the_file_its_hash_and_the_choices()
    {
        var rows = new List<ImportRowChoice>
        {
            new() { Key = "0", Action = ImportRowChoice.ActionCreate },
            new() { Key = "1", Action = ImportRowChoice.ActionUpdate, CurrentHash = "h1" },
        };

        var started = await Sut().StartApplyAsync("test", new() { FileId = "file-1", ContentHash = Hash, Rows = rows }, default);

        started.JobId.Should().Be("job-1");
        _started!.FileId.Should().Be("file-1");
        _started.ContentHash.Should().Be(Hash);
        _started.Format.Should().Be("blocks.test");
        _started.Rows.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_typed_in_secret_is_queued_encrypted_and_other_fields_as_typed()
    {
        var tenants = new Mock<ITenants>();
        var tenant = DataTransferTestSupport.Tenant(TenantKey, "Project", "dev");
        tenant.TenantSalt = "salt-1";
        tenants.Setup(t => t.GetTenantByID(TenantKey)).Returns(tenant);
        var helper = DataTransferTestSupport.Helper(tenants: tenants.Object);
        var sut = new TransferImportService(
            new TransferAreaRegistry([new SecretArea()]),
            [_previewer], _files.Object, helper, _jobs.Object);
        var rows = new List<ImportRowChoice>
        {
            new()
            {
                Key = "0",
                Action = ImportRowChoice.ActionCreate,
                Fields = new Dictionary<string, System.Text.Json.Nodes.JsonNode?> { ["secret"] = "s3cret", ["url"] = "https://x" },
            },
        };

        await sut.StartApplyAsync("test", new() { FileId = "file-1", ContentHash = Hash, Rows = rows }, default);

        var fields = _started!.Rows.Single().Fields!;
        fields["url"]!.GetValue<string>().Should().Be("https://x");
        var queued = fields["secret"]!.GetValue<string>();
        queued.Should().NotContain("s3cret");
        helper.UnprotectInput(queued).Should().Be("s3cret");
    }

    private sealed class SecretArea : TransferArea
    {
        public override string Area => "test";

        public override string Format => "blocks.test";

        public override int FormatVersion => 1;

        public override TransferKeyKind KeyKind => TransferKeyKind.Name;

        public override long MaxImportFileBytes => 1000;

        public override IReadOnlyCollection<string> SecretFields => ["secret"];
    }

    [Fact]
    public async Task A_replaced_file_is_file_changed_and_nothing_is_queued()
    {
        var error = await Refused(() => Sut().StartApplyAsync("test", new() { FileId = "file-1", ContentHash = "other" }, default));

        error.Code.Should().Be(DataTransferCodes.FileChanged);
        error.Status.Should().Be(409);
        _started.Should().BeNull();
    }

    [Fact]
    public async Task An_item_changed_since_the_preview_is_changed_after_preview_with_its_key()
    {
        _previewer.Hash = "h2";
        var rows = new List<ImportRowChoice> { new() { Key = "1", Action = ImportRowChoice.ActionUpdate, CurrentHash = "h1" } };

        var error = await Refused(() => Sut().StartApplyAsync("test", new() { FileId = "file-1", ContentHash = Hash, Rows = rows }, default));

        error.Code.Should().Be(DataTransferCodes.ChangedAfterPreview);
        error.Status.Should().Be(409);
        error.Values!["keys"].Should().BeEquivalentTo(new[] { "1" });
        _started.Should().BeNull();
    }

    [Fact]
    public async Task A_copy_in_a_tick_only_area_is_invalid_choices()
    {
        var rows = new List<ImportRowChoice> { new() { Key = "1", Action = ImportRowChoice.ActionCopy } };

        (await Refused(() => Sut().StartApplyAsync("test", new() { FileId = "file-1", ContentHash = Hash, Rows = rows }, default)))
            .Code.Should().Be(DataTransferCodes.InvalidChoices);
    }

    [Fact]
    public async Task A_copy_is_allowed_where_the_area_offers_it()
    {
        var rows = new List<ImportRowChoice> { new() { Key = "1", Action = ImportRowChoice.ActionCopy } };

        await Sut(new TestImportArea(choice: TransferRowChoice.UpdateCopySkip)).StartApplyAsync("test", new() { FileId = "file-1", ContentHash = Hash, Rows = rows }, default);

        _started.Should().NotBeNull();
    }

    [Fact]
    public async Task An_unknown_row_key_is_invalid_choices()
    {
        var rows = new List<ImportRowChoice> { new() { Key = "7", Action = ImportRowChoice.ActionCreate } };

        (await Refused(() => Sut().StartApplyAsync("test", new() { FileId = "file-1", ContentHash = Hash, Rows = rows }, default)))
            .Code.Should().Be(DataTransferCodes.InvalidChoices);
    }

    [Fact]
    public async Task No_file_id_is_file_required()
    {
        (await Refused(() => Sut().PreviewAsync("test", new(), default))).Code.Should().Be(DataTransferCodes.FileRequired);
        (await Refused(() => Sut().StartApplyAsync("test", null, default))).Code.Should().Be(DataTransferCodes.FileRequired);
    }

    [Fact]
    public void Read_options_carry_the_areas_limit()
    {
        new TestImportArea().ReadOptions.MaxFileBytes.Should().Be(1000);
    }
}
