using System.Net;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DomainService.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Storage.DomainService.Services;

namespace Shared.Tests.DataTransfer.Jobs;

public sealed class TransferFileStoreTests
{
    private sealed class RecordingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, byte[] Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request, request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct)));
            return new HttpResponseMessage(status);
        }
    }

    private readonly Mock<IFileManagementService> _files = new();
    private readonly Mock<IFileDirectoryManagementService> _directories = new();
    private readonly Mock<IFileDirectoryRepository> _directoryRepository = new();

    private TransferFileStore Sut(RecordingHandler handler)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(TransferFileStore.HttpClientName)).Returns(() => new HttpClient(handler, disposeHandler: false));
        return new TransferFileStore(_files.Object, _directories.Object, _directoryRepository.Object, factory.Object, NullLogger<TransferFileStore>.Instance);
    }

    private void Issue(bool completionRequired = false, Dictionary<string, string>? headers = null) =>
        _files.Setup(f => f.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
            .ReturnsAsync(new GetPreSignedUrlForUploadResponse
            {
                IsSuccess = true,
                UploadUrl = "https://storage.example.test/up?sig=1",
                FileId = "file-7",
                FileVersionId = "v-1",
                UploadCompletionRequired = completionRequired,
                RequiredHeaders = headers,
            });

    [Fact]
    public async Task The_put_carries_exactly_the_required_headers_and_the_content()
    {
        Issue(headers: new() { ["x-ms-blob-type"] = "BlockBlob", ["Content-Type"] = "application/json" });
        var http = new RecordingHandler(HttpStatusCode.Created);

        var id = await Sut(http).SaveAsync(new MemoryStream("[1]"u8.ToArray()), 3, "s.json", TransferAreas.Logs, default);

        id.Should().Be("file-7");
        var (request, body) = http.Requests.Single();
        request.Method.Should().Be(HttpMethod.Put);
        request.Headers.GetValues("x-ms-blob-type").Should().Equal("BlockBlob");
        request.Content!.Headers.ContentType!.MediaType.Should().Be("application/json");
        request.Headers.Select(h => h.Key).Should().Equal("x-ms-blob-type");
        body.Should().Equal("[1]"u8.ToArray());
        _files.Verify(f => f.GetPerSignedUrlForUploadAsync(It.Is<GetPreSignedUrlForUploadRequest>(r =>
            r.Name == "s.json" && r.ParentDirectoryId == "" && r.ModuleName == ModuleName.Default_Cloud && r.Tags == "[\"File\"]" && r.MetaData.Contains("Data transfer export"))));
        _files.Verify(f => f.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()), Times.Never);
    }

    [Fact]
    public async Task The_metadata_is_in_the_shape_storage_reads()
    {
        GetPreSignedUrlForUploadRequest? sent = null;
        _files.Setup(f => f.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
            .Callback<GetPreSignedUrlForUploadRequest>(r => sent = r)
            .ReturnsAsync(new GetPreSignedUrlForUploadResponse { IsSuccess = false });

        await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream(), 0, "s.json", TransferAreas.Logs, default);

        // The same call Storage makes in FileManagementService.CreateNewFileAsync.
        var meta = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, MetaValue>>(sent!.MetaData!)!;
        meta["FileName"].Value.Should().Be("s.json");
        meta["FileName"].Type.Should().Be("String");
        meta["Report"].Value.Should().Be("Data transfer export");
    }

    [Fact]
    public async Task An_empty_file_is_put_with_content_length_zero()
    {
        Issue();
        var http = new RecordingHandler(HttpStatusCode.OK);

        (await Sut(http).SaveAsync(new MemoryStream(), 0, "logs.jsonl", TransferAreas.Logs, default)).Should().Be("file-7");

        http.Requests.Single().Request.Content!.Headers.ContentLength.Should().Be(0);
    }

    [Fact]
    public async Task A_required_completion_must_be_verified()
    {
        Issue(completionRequired: true);
        _files.Setup(f => f.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()))
            .ReturnsAsync(new CompleteUploadResponse { IsSuccess = true, VerificationStatus = FileVerificationStatus.Verified });

        (await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream("x"u8.ToArray()), 1, "a.json", TransferAreas.Logs, default)).Should().Be("file-7");
        _files.Verify(f => f.CompleteUploadAsync(It.Is<CompleteUploadRequest>(r => r.FileId == "file-7" && r.FileVersionId == "v-1")));
    }

    [Fact]
    public async Task A_rejected_completion_or_a_failed_put_deletes_the_issued_file_and_returns_null()
    {
        Issue(completionRequired: true);
        _files.Setup(f => f.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()))
            .ReturnsAsync(new CompleteUploadResponse { VerificationStatus = FileVerificationStatus.Rejected });
        _files.Setup(f => f.DeleteFileForDirectoryCascadeAsync(It.IsAny<DeleteFileRequest>())).ReturnsAsync(new BaseResponse { IsSuccess = true });

        (await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream("x"u8.ToArray()), 1, "a.json", TransferAreas.Logs, default)).Should().BeNull();
        (await Sut(new RecordingHandler(HttpStatusCode.Forbidden)).SaveAsync(new MemoryStream("x"u8.ToArray()), 1, "a.json", TransferAreas.Logs, default)).Should().BeNull();

        _files.Verify(f => f.DeleteFileForDirectoryCascadeAsync(It.Is<DeleteFileRequest>(r => r.FileId == "file-7" && r.Permanent)), Times.Exactly(2));
    }

    [Fact]
    public async Task No_upload_url_returns_null_without_a_put()
    {
        _files.Setup(f => f.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
            .ReturnsAsync(new GetPreSignedUrlForUploadResponse { IsSuccess = false });
        var http = new RecordingHandler(HttpStatusCode.OK);

        (await Sut(http).SaveAsync(new MemoryStream(), 0, "a.json", TransferAreas.Logs, default)).Should().BeNull();
        http.Requests.Should().BeEmpty();
    }

    private static FileDirectory Folder(string id, string name) => new() { ItemId = id, Name = name, ConfigurationName = "Azure" };

    private void DefaultCloud() =>
        _directories.Setup(d => d.GetDefaultDirectoryByModuleNameAsync("Default_Cloud", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Folder("default-cloud", "Default"));

    private void Children(params FileDirectory[] children) =>
        _directoryRepository.Setup(r => r.FindChildrenAsync("default-cloud", null, null, 50, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. children]);

    private void VerifyParent(string parentId) =>
        _files.Verify(f => f.GetPerSignedUrlForUploadAsync(It.Is<GetPreSignedUrlForUploadRequest>(r => r.ParentDirectoryId == parentId)));

    [Theory]
    [InlineData(TransferAreas.Workflow, "Workflow")]
    [InlineData(TransferAreas.Scheduler, "Schedule")]
    [InlineData(TransferAreas.Logs, null)]
    [InlineData(TransferAreas.Traces, null)]
    public void Each_area_has_its_folder(string area, string? folder) => TransferFileStore.FolderName(area).Should().Be(folder);

    [Fact]
    public async Task A_workflow_export_goes_in_the_existing_workflow_folder()
    {
        Issue();
        DefaultCloud();
        Children(Folder("other", "Workflows old"), Folder("wf-folder", "workflow"));

        await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream(), 0, "w.json", TransferAreas.Workflow, default);

        VerifyParent("wf-folder");
        _directories.Verify(d => d.CreateDirectoryAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(),
            It.IsAny<string?>(), It.IsAny<string[]?>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_missing_folder_is_made_under_cloud_default()
    {
        Issue();
        DefaultCloud();
        Children();
        _directories.Setup(d => d.CreateDirectoryAsync("Schedule", "default-cloud", null, "Azure", null, null, null, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DirectoryOperationResult.Success("new-folder"));

        await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream(), 0, "s.json", TransferAreas.Scheduler, default);

        VerifyParent("new-folder");
    }

    [Fact]
    public async Task A_folder_made_by_another_job_at_the_same_moment_is_used()
    {
        Issue();
        DefaultCloud();
        _directoryRepository.SetupSequence(r => r.FindChildrenAsync("default-cloud", null, null, 50, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([])
            .ReturnsAsync([Folder("theirs", "Workflow")]);
        _directories.Setup(d => d.CreateDirectoryAsync("Workflow", "default-cloud", null, "Azure", null, null, null, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DirectoryOperationResult.Failure(Storage.DomainService.Enums.DirectoryOperationStatus.NameConflict));

        await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream(), 0, "w.json", TransferAreas.Workflow, default);

        VerifyParent("theirs");
    }

    [Fact]
    public async Task Without_a_folder_the_file_goes_in_cloud_default()
    {
        Issue();
        _directories.Setup(d => d.GetDefaultDirectoryByModuleNameAsync("Default_Cloud", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("mongo down"));

        (await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream(), 0, "w.json", TransferAreas.Workflow, default))
            .Should().Be("file-7");

        VerifyParent("");
    }

    [Fact]
    public async Task Delete_counts_a_missing_file_as_gone()
    {
        _files.SetupSequence(f => f.DeleteFileForDirectoryCascadeAsync(It.IsAny<DeleteFileRequest>()))
            .ReturnsAsync(new BaseResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["file_not_found"] = "x" } })
            .ReturnsAsync(new BaseResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["storage_down"] = "x" } });
        var sut = Sut(new RecordingHandler(HttpStatusCode.OK));

        (await sut.DeleteAsync("f")).Should().BeTrue();
        (await sut.DeleteAsync("f")).Should().BeFalse();
    }
}
