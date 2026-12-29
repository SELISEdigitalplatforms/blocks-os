using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Tests.Infrastructure;
using DomainService.Configuration;
using DomainService.Storage;
using DomainService.Storage.Dms;
using DomainService.Storage.Validators;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Storage.DomainService.Entities;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using File = Blocks.Genesis.Entities.Data.File;
using FileDirectory = Blocks.Genesis.Entities.Data.FileDirectory;

namespace Storage.DomainService.Tests;

/// <summary>
/// Uploads to an SFTP-backed configuration (#438). It has no pre-signed URL, so those requests are refused with a clear
/// error and no side effect instead of a server error; the local upload is the supported way, also at a storage's root.
/// </summary>
public sealed class FileManagementServiceSftpUploadTests : IDisposable
{
    private const string ExistingItemId = "file-1";
    private static readonly Dictionary<string, string> NotSupported = new() { ["StorageStrategy"] = "pre_signed_upload_not_supported" };

    private readonly Mock<IFileRepository> _fileRepository = new();
    private readonly Mock<IFileVersionRepository> _versionRepository = new();
    private readonly Mock<IStorageConfigurationProvider> _configurationProvider = new();
    private readonly Mock<IStorageServiceFactory> _storageServiceFactory = new();
    private readonly Mock<IStorageService> _storageService = new();
    private readonly Mock<IFileDirectoryRepository> _directoryRepository = new();
    private readonly Mock<IObjectAccessResolver> _accessResolver = new();

    public FileManagementServiceSftpUploadTests()
    {
        BlocksTestContext.Set();
        var configuration = new StorageConfiguration { Name = "Sftp", StorageStrategy = "SftpStorage" };
        _configurationProvider.Setup(p => p.GetByNameAsync("Sftp", It.IsAny<CancellationToken>())).ReturnsAsync(configuration);
        _accessResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ObjectResourceDescriptor>(), It.IsAny<ObjectPermission>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _directoryRepository
            .Setup(r => r.GetDirectoryByItemIDAsync(It.IsAny<string>()))
            .ReturnsAsync((string id) => new FileDirectory { ItemId = id });
        _fileRepository
            .Setup(r => r.GetFileByItemIdAsync(ExistingItemId))
            .ReturnsAsync(new File { ItemId = ExistingItemId, Name = "report.pdf" });
        _storageService
            .Setup(s => s.UploadFileToSftpAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IFormFile>()))
            .ReturnsAsync(true);
        _storageServiceFactory.Setup(f => f.GetStorageService(It.IsAny<StorageConfiguration>())).Returns(_storageService.Object);
    }

    public void Dispose() => BlocksTestContext.Clear();

    private FileManagementService CreateSut() => new(
        _fileRepository.Object,
        _storageServiceFactory.Object,
        _versionRepository.Object,
        _configurationProvider.Object,
        _directoryRepository.Object,
        new GetPreSignedUrlForUploadRequestValidator(),
        new LocalStorageUploadRequestValidator(Mock.Of<IFileDirectoryRepository>()),
        Mock.Of<IValidator<UpdateFileRequest>>(),
        Mock.Of<Blocks.Genesis.IMessageClient>(),
        _accessResolver.Object,
        Mock.Of<IObjectAccessRepository>(),
        new UploadKeyRouter(),
        Mock.Of<IUploadVerificationService>(),
        NullLogger<FileManagementService>.Instance);

    private void NothingWritten()
    {
        _storageServiceFactory.Verify(f => f.GetStorageService(It.IsAny<StorageConfiguration>()), Times.Never);
        _fileRepository.Verify(r => r.CreateFileAsync(It.IsAny<File>()), Times.Never);
        _versionRepository.Verify(r => r.CreateFileVersionAsync(It.IsAny<FileVersion>()), Times.Never);
        // Taking a version number increments the file's version counter: a write too.
        _versionRepository.Verify(r => r.GetLatestFileVersionNumberAsync(It.IsAny<string>()), Times.Never);
    }

    private static LocalStorageUploadRequest Local(string? parentDirectoryId) => new()
    {
        Name = "a.txt", ParentDirectoryId = parentDirectoryId!, MetaData = "{}", Tags = "[]", ConfigurationName = "Sftp",
        File = Mock.Of<IFormFile>(f => f.Length == 1),
    };

    [Theory]
    [InlineData(null)]
    [InlineData(ExistingItemId)]
    public async Task A_pre_signed_upload_is_refused_without_side_effects(string? itemId)
    {
        var response = await CreateSut().GetPerSignedUrlForUploadAsync(new GetPreSignedUrlForUploadRequest
        {
            Name = "a.txt", ItemId = itemId, ParentDirectoryId = "dir-1", ConfigurationName = "Sftp",
        });

        response.IsSuccess.Should().BeFalse();
        response.Errors.Should().Equal(NotSupported);
        NothingWritten();
    }

    [Fact]
    public async Task Creating_a_file_version_is_refused_without_side_effects()
    {
        var response = await CreateSut().CreateFileVersionAsync(new CreateFileVersionRequest { FileId = ExistingItemId, ConfigurationName = "Sftp" });

        response.IsSuccess.Should().BeFalse();
        response.Errors.Should().Equal(NotSupported);
        NothingWritten();
    }

    [Fact]
    public async Task A_local_upload_with_an_empty_parent_goes_to_the_default_folder()
    {
        _directoryRepository
            .Setup(r => r.GetDefaultDirectoryByModuleNameAsync("Default_Cloud", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileDirectory { ItemId = "default-dir" });

        var response = await CreateSut().UploadFileToLocalStorageAsync(Local(""));

        response.IsSuccess.Should().BeTrue();
        _fileRepository.Verify(r => r.CreateFileAsync(It.Is<File>(f => f.DirectoryId == "default-dir")), Times.Once);
    }

    [Fact]
    public async Task A_local_upload_with_an_empty_parent_and_no_default_folder_is_refused()
    {
        var response = await CreateSut().UploadFileToLocalStorageAsync(Local(""));

        response.Errors.Should().Equal(new Dictionary<string, string> { ["ParentDirectoryId"] = "default_directory_not_found" });
        NothingWritten();
    }

    [Fact]
    public async Task A_local_upload_without_a_parent_keeps_having_none()
    {
        var response = await CreateSut().UploadFileToLocalStorageAsync(Local(null));

        response.IsSuccess.Should().BeTrue();
        _fileRepository.Verify(r => r.CreateFileAsync(It.Is<File>(f => f.DirectoryId == string.Empty)), Times.Once);
        _directoryRepository.Verify(r => r.GetDefaultDirectoryByModuleNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
