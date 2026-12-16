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

        var id = await Sut(http).SaveAsync(new MemoryStream("[1]"u8.ToArray()), 3, "s.json", null, default);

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

        await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream(), 0, "s.json", null, default);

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

        (await Sut(http).SaveAsync(new MemoryStream(), 0, "logs.jsonl", null, default)).Should().Be("file-7");

        http.Requests.Single().Request.Content!.Headers.ContentLength.Should().Be(0);
    }

    [Fact]
    public async Task A_required_completion_must_be_verified()
    {
        Issue(completionRequired: true);
        _files.Setup(f => f.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()))
            .ReturnsAsync(new CompleteUploadResponse { IsSuccess = true, VerificationStatus = FileVerificationStatus.Verified });

        (await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream("x"u8.ToArray()), 1, "a.json", null, default)).Should().Be("file-7");
        _files.Verify(f => f.CompleteUploadAsync(It.Is<CompleteUploadRequest>(r => r.FileId == "file-7" && r.FileVersionId == "v-1")));
    }

    [Fact]
    public async Task A_rejected_completion_or_a_failed_put_deletes_the_issued_file_and_returns_null()
    {
        Issue(completionRequired: true);
        _files.Setup(f => f.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()))
            .ReturnsAsync(new CompleteUploadResponse { VerificationStatus = FileVerificationStatus.Rejected });
        _files.Setup(f => f.DeleteFileForDirectoryCascadeAsync(It.IsAny<DeleteFileRequest>())).ReturnsAsync(new BaseResponse { IsSuccess = true });

        (await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream("x"u8.ToArray()), 1, "a.json", null, default)).Should().BeNull();
        (await Sut(new RecordingHandler(HttpStatusCode.Forbidden)).SaveAsync(new MemoryStream("x"u8.ToArray()), 1, "a.json", null, default)).Should().BeNull();

        _files.Verify(f => f.DeleteFileForDirectoryCascadeAsync(It.Is<DeleteFileRequest>(r => r.FileId == "file-7" && r.Permanent)), Times.Exactly(2));
    }

    [Fact]
    public async Task No_upload_url_returns_null_without_a_put()
    {
        _files.Setup(f => f.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
            .ReturnsAsync(new GetPreSignedUrlForUploadResponse { IsSuccess = false });
        var http = new RecordingHandler(HttpStatusCode.OK);

        (await Sut(http).SaveAsync(new MemoryStream(), 0, "a.json", null, default)).Should().BeNull();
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

    [Fact]
    public async Task A_workflow_export_goes_in_the_existing_workflow_folder()
    {
        Issue();
        DefaultCloud();
        Children(Folder("other", "Workflows old"), Folder("wf-folder", "workflow"));

        await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream(), 0, "w.json", "Workflow", default);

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

        await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream(), 0, "s.json", "Schedule", default);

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

        await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream(), 0, "w.json", "Workflow", default);

        VerifyParent("theirs");
    }

    [Fact]
    public async Task Without_a_folder_the_file_goes_in_cloud_default()
    {
        Issue();
        _directories.Setup(d => d.GetDefaultDirectoryByModuleNameAsync("Default_Cloud", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("mongo down"));

        (await Sut(new RecordingHandler(HttpStatusCode.OK)).SaveAsync(new MemoryStream(), 0, "w.json", "Workflow", default))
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

    private sealed class ContentHandler(HttpStatusCode status, byte[] body, long? declaredLength = null) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            var content = new ByteArrayContent(body);
            content.Headers.ContentLength = declaredLength ?? body.Length;
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        }
    }

    private TransferFileStore Sut(HttpMessageHandler handler)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(TransferFileStore.HttpClientName)).Returns(() => new HttpClient(handler, disposeHandler: false));
        return new TransferFileStore(_files.Object, _directories.Object, _directoryRepository.Object, factory.Object, NullLogger<TransferFileStore>.Instance);
    }

    private void Stored(long size, string? url = "https://storage.example.test/f?sig=1") =>
        _files.Setup(f => f.GetUrlForDownloadFileAsync(It.Is<GetFileRequest>(r => r.FileId == "file-7")))
            .ReturnsAsync(url is null ? null : new FileResponse { Url = url, SizeInBytes = size });

    [Fact]
    public async Task An_import_upload_is_private_in_the_area_folder()
    {
        Issue(completionRequired: true, headers: new() { ["x-ms-blob-type"] = "BlockBlob" });
        DefaultCloud();
        Children(Folder("wf-folder", "Workflow"));

        var upload = await Sut(new RecordingHandler(HttpStatusCode.OK)).CreateUploadAsync("w.json", "Workflow", default);

        upload.FileId.Should().Be("file-7");
        upload.UploadUrl.Should().Be("https://storage.example.test/up?sig=1");
        upload.Headers.Should().ContainKey("x-ms-blob-type");
        upload.FileVersionId.Should().Be("v-1");
        _files.Verify(f => f.GetPerSignedUrlForUploadAsync(It.Is<GetPreSignedUrlForUploadRequest>(r =>
            r.AccessModifier == "Private" && r.ParentDirectoryId == "wf-folder" && r.Name == "w.json")));
    }

    [Fact]
    public async Task An_import_upload_without_completion_has_no_version()
    {
        Issue();

        var upload = await Sut(new RecordingHandler(HttpStatusCode.OK)).CreateUploadAsync("w.json", null, default);

        upload.FileVersionId.Should().BeNull();
    }

    [Fact]
    public async Task An_import_upload_storage_refuses_is_storage_failed()
    {
        _files.Setup(f => f.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
            .ReturnsAsync(new GetPreSignedUrlForUploadResponse { IsSuccess = false });

        var act = () => Sut(new RecordingHandler(HttpStatusCode.OK)).CreateUploadAsync("w.json", null, default);

        (await act.Should().ThrowAsync<Blocks.DataTransfer.DataTransferException>()).Which.Code.Should().Be("STORAGE_FAILED");
    }

    [Fact]
    public async Task A_read_returns_the_bytes()
    {
        Stored(3);

        var bytes = await Sut(new ContentHandler(HttpStatusCode.OK, "[1]"u8.ToArray())).ReadAsync("file-7", null, 10, default);

        bytes.Should().Equal("[1]"u8.ToArray());
        _files.Verify(f => f.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()), Times.Never);
    }

    [Fact]
    public async Task A_read_with_a_version_completes_the_upload_first()
    {
        Stored(3);

        await Sut(new ContentHandler(HttpStatusCode.OK, "[1]"u8.ToArray())).ReadAsync("file-7", "v-1", 10, default);

        _files.Verify(f => f.CompleteUploadAsync(It.Is<CompleteUploadRequest>(r => r.FileId == "file-7" && r.FileVersionId == "v-1")));
    }

    [Fact]
    public async Task A_file_without_a_url_is_not_found()
    {
        Stored(3, url: null);

        var act = () => Sut(new ContentHandler(HttpStatusCode.OK, [])).ReadAsync("file-7", null, 10, default);

        var error = (await act.Should().ThrowAsync<Blocks.DataTransfer.DataTransferException>()).Which;
        error.Code.Should().Be("FILE_NOT_FOUND");
        error.Status.Should().Be(404);
    }

    [Fact]
    public async Task A_stored_size_over_the_limit_is_too_large_without_a_download()
    {
        Stored(11);
        var http = new ContentHandler(HttpStatusCode.OK, []);

        var act = () => Sut(http).ReadAsync("file-7", null, 10, default);

        (await act.Should().ThrowAsync<Blocks.DataTransfer.DataTransferException>()).Which.Status.Should().Be(413);
        http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_body_longer_than_the_limit_is_cut_off()
    {
        Stored(3);

        var act = () => Sut(new ContentHandler(HttpStatusCode.OK, new byte[11], declaredLength: 3)).ReadAsync("file-7", null, 10, default);

        (await act.Should().ThrowAsync<Blocks.DataTransfer.DataTransferException>()).Which.Code.Should().Be("FILE_TOO_LARGE");
    }
}
