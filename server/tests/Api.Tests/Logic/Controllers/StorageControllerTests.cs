using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using Api.Controllers.Logic;
using DomainService.Storage;
using FluentAssertions;
using Moq;
using Storage.DomainService.Enums;
using StorageDriver;

namespace Api.Tests.Logic.Controllers
{
    /// <summary>
    /// Unit tests for <see cref="StorageController"/>'s pure pass-through actions. P1.7's Logic
    /// compatibility wrapper and P1.9's Logic compatibility route both just forward to
    /// <see cref="IStorageDriverService"/> (which delegates to blocks-data's own verification
    /// pipeline) without duplicating any logic, so these tests only need to prove the exact object
    /// the driver returns reaches the caller unchanged - including the Phase 1 fields the driver
    /// added after this controller's routes were first written.
    /// </summary>
    public class StorageControllerTests
    {
        private readonly Mock<IStorageDriverService> _storageDriverService = new();
        private readonly StorageController _controller;

        public StorageControllerTests()
        {
            _controller = new StorageController(_storageDriverService.Object);
        }

        [Fact]
        public async Task GetPreSignedUrlForUpload_ReturnsTheExpandedDriverResponseUnchanged()
        {
            var request = new GetPreSignedUrlForUploadRequest { Name = "report.pdf" };
            var driverResponse = new GetPreSignedUrlForUploadResponse
            {
                IsSuccess = true,
                FileId = "file-1",
                UploadUrl = "https://provider/upload?sig=abc",
                FileVersionId = "version-1",
                UploadUrlExpiresAtUtc = DateTime.UtcNow.AddMinutes(10),
                RequiredHeaders = new Dictionary<string, string> { ["x-ms-blob-type"] = "BlockBlob" },
                UploadCompletionRequired = true,
                VerificationStatus = FileVerificationStatus.Quarantined,
            };
            _storageDriverService.Setup(s => s.GetPerSignedUrlForUploadAsync(request)).ReturnsAsync(driverResponse);

            var result = await _controller.GetPreSignedUrlForUpload(request);

            result.Should().BeSameAs(driverResponse);
            result.FileVersionId.Should().Be("version-1");
            result.UploadCompletionRequired.Should().BeTrue();
            result.RequiredHeaders.Should().ContainKey("x-ms-blob-type");
            result.VerificationStatus.Should().Be(FileVerificationStatus.Quarantined);
        }

        [Fact]
        public async Task UploadFileToLocalStorage_DelegatesToTheStorageDriverAndReturnsItsResponseUnchanged()
        {
            var request = new LocalStorageUploadRequest { Name = "logo.png", File = Mock.Of<Microsoft.AspNetCore.Http.IFormFile>() };
            var driverResponse = new LocalStorageUploadResponse { IsSuccess = true, FileId = "file-1" };
            _storageDriverService.Setup(s => s.UploadFileToLocalStorageAsync(request)).ReturnsAsync(driverResponse);

            (await _controller.UploadFileToLocalStorage(request)).Should().BeSameAs(driverResponse);
        }

        [Fact]
        public async Task CompleteUpload_DelegatesToTheStorageDriverAndReturnsItsResponseUnchanged()
        {
            var request = new CompleteUploadRequest { FileId = "file-1", FileVersionId = "version-1" };
            var driverResponse = new CompleteUploadResponse
            {
                IsSuccess = true,
                FileId = "file-1",
                FileVersionId = "version-1",
                VerificationStatus = FileVerificationStatus.Verified,
            };
            _storageDriverService.Setup(s => s.CompleteUploadAsync(request)).ReturnsAsync(driverResponse);

            var result = await _controller.CompleteUpload(request);

            result.Should().BeSameAs(driverResponse);
            _storageDriverService.Verify(s => s.CompleteUploadAsync(request), Times.Once);
        }

        // blocks-os-net-react#229 H8: Logic GetFile/GetFiles return the driver's (FileManagementService's)
        // resolved parent directory exactly as the Data endpoints do.
        [Fact]
        public async Task GetFile_ReturnsTheDriversParentDirectoryIdUnchanged_H8()
        {
            var request = new GetFileRequest { FileId = "file-1" };
            var driverResponse = new FileResponse { ItemId = "file-1", ParentDirectoryID = "dir-A", IsSuccess = true };
            _storageDriverService.Setup(s => s.GetUrlForDownloadFileAsync(request)).ReturnsAsync(driverResponse);

            var result = await _controller.GetFile(request);

            result.Should().BeSameAs(driverResponse);
            result!.ParentDirectoryID.Should().Be("dir-A");
        }

        [Fact]
        public async Task GetFiles_ReturnsEachDriverParentDirectoryIdUnchanged_H8()
        {
            var request = new GetFilesRequest { FileIds = ["file-1", "file-2"] };
            var driverResponse = new List<FileResponse>
            {
                new() { ItemId = "file-1", ParentDirectoryID = "dir-A", IsSuccess = true },
                new() { ItemId = "file-2", ParentDirectoryID = "dir-B", IsSuccess = true },
            };
            _storageDriverService.Setup(s => s.GetMultipleUrlsForDownloadFileAsync(request)).ReturnsAsync(driverResponse);

            var result = await _controller.GetFiles(request);

            result.Should().BeSameAs(driverResponse);
            result!.Select(f => f.ParentDirectoryID).Should().Equal("dir-A", "dir-B");
        }

        [Fact]
        public async Task CompleteUpload_RejectionFromTheDriver_IsForwardedUnchanged()
        {
            var request = new CompleteUploadRequest { FileId = "file-1", FileVersionId = "version-1" };
            var driverResponse = new CompleteUploadResponse
            {
                IsSuccess = true,
                FileId = "file-1",
                FileVersionId = "version-1",
                VerificationStatus = FileVerificationStatus.Rejected,
                RejectionReason = "size_exceeds_declared",
            };
            _storageDriverService.Setup(s => s.CompleteUploadAsync(request)).ReturnsAsync(driverResponse);

            var result = await _controller.CompleteUpload(request);

            result.VerificationStatus.Should().Be(FileVerificationStatus.Rejected);
            result.RejectionReason.Should().Be("size_exceeds_declared");
        }
    }
}
