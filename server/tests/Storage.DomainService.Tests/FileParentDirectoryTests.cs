using Blocks.Genesis;
using DomainService.Configuration;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using Storage.DomainService.Dtos;
using Storage.DomainService.Entities;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using Storage.DomainService.Utilities;
using DataGateway.DomainService.Tests.Infrastructure;
using Blocks.Genesis.Entities.Data;
using File = Blocks.Genesis.Entities.Data.File;

namespace Storage.DomainService.Tests;

/// <summary>
/// blocks-os-net-react#229, spec 6.1: the resolution rule itself, and the service paths that carry its result
/// (get-files-info resolves in <see cref="FileManagementService.GetFilesInfoAsync"/>; get-file and get-files pass
/// the repository's already-resolved value through). Repositories and providers are mocked here; the Mongo element
/// mapping is covered by <see cref="FileParentDirectoryReadTests"/>.
/// </summary>
public sealed class FileParentDirectoryTests : IDisposable
{
    private readonly Mock<IFileRepository> _fileRepository = new();
    private readonly Mock<IStorageServiceFactory> _storageServiceFactory = new();
    private readonly Mock<IStorageConfigurationProvider> _configurationProvider = new();
    private readonly Mock<IObjectAccessResolver> _accessResolver = new();
    private readonly Mock<IObjectAccessRepository> _accessRepository = new();
    private readonly Mock<IStorageService> _storageService = new();

    public FileParentDirectoryTests()
    {
        BlocksTestContext.Set(userId: "user-1", tenantId: "tenant-1");

        _accessResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ObjectResourceDescriptor>(), It.IsAny<ObjectPermission>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _accessRepository
            .Setup(r => r.WriteAuditAsync(It.IsAny<ObjectAuditLog>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _configurationProvider
            .Setup(r => r.GetByNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageConfiguration { Name = "Default", StorageStrategy = "Azure" });
        _storageServiceFactory.Setup(f => f.GetStorageService(It.IsAny<StorageConfiguration>())).Returns(_storageService.Object);
        _storageService
            .Setup(s => s.GetDownloadUrlAsync(It.IsAny<DownloadUrlRequest>()))
            .ReturnsAsync(new SignedDownloadUrl { Url = "https://provider/file-1", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5) });
    }

    public void Dispose() => BlocksTestContext.Clear();

    private FileManagementService CreateSut() => new(
        _fileRepository.Object,
        _storageServiceFactory.Object,
        Mock.Of<IFileVersionRepository>(),
        _configurationProvider.Object,
        Mock.Of<IFileDirectoryRepository>(),
        Mock.Of<IValidator<GetPreSignedUrlForUploadRequest>>(),
        Mock.Of<IValidator<LocalStorageUploadRequest>>(),
        Mock.Of<IValidator<UpdateFileRequest>>(),
        Mock.Of<IMessageClient>(),
        _accessResolver.Object,
        _accessRepository.Object,
        Mock.Of<IUploadKeyRouter>(),
        Mock.Of<IUploadVerificationService>(),
        NullLogger<FileManagementService>.Instance,
        Mock.Of<IObjectItemWriter>());

    // Resolve (spec 6.1, examples E1-E7)

    [Theory]
    [InlineData("dir-A", null, "dir-A")]      // E1 new upload
    [InlineData(null, "dir-L", "dir-L")]      // E2 legacy, never moved
    [InlineData("dir-B", "dir-L", "dir-B")]   // E3 / C1 legacy, moved after the rename
    [InlineData("", null, null)]              // E4 / C3 root
    [InlineData("   ", "", null)]             // E5 / C3 blank both
    [InlineData(null, null, null)]            // E6 / C4 neither element
    [InlineData("", "dir-L", "dir-L")]        // E7 / C2 empty DirectoryId with legacy
    [InlineData("   ", "dir-L", "dir-L")]     // C13 whitespace DirectoryId with legacy
    [InlineData("\t\n", "  ", null)]          // C3 any whitespace counts as blank
    [InlineData(null, "   ", null)]           // C3 whitespace-only legacy value
    [InlineData(" dir-A ", null, " dir-A ")]  // 6.1 a non-blank value is returned unchanged, not trimmed
    [InlineData(null, " dir-L ", " dir-L ")]  // 6.1 the same for the legacy value
    public void Resolve_follows_the_spec_rule(string? directoryId, string? legacy, string? expected)
    {
        FileParentDirectory.Resolve(directoryId, legacy).Should().Be(expected);
    }

    // get-files-info: an impersonated session, whose page comes straight from the repository

    private static void Impersonate() => BlocksContext.SetContext(BlocksContext.Create(
        tenantId: "tenant-1", roles: ["clouduser"], userId: "user-1", isAuthenticated: true, requestUri: "/files",
        organizationId: "org-1", expireOn: DateTime.UtcNow.AddHours(1), email: "user@example.com", permissions: [],
        userName: "user", phoneNumber: "", displayName: "User", oauthToken: "", originalTenantId: "root", impersonated: true));

    [Fact]
    public async Task GetFilesInfo_resolves_each_item_and_keeps_count_and_order_H3_C12()
    {
        Impersonate();
        var items = new List<GetFile>
        {
            new() { ItemId = "f-3", StoredDirectoryId = "dir-A" },
            new() { ItemId = "f-1", StoredDirectoryId = "dir-B", ParentDirectoryID = "dir-L" },
            new() { ItemId = "f-2", StoredDirectoryId = "", ParentDirectoryID = "dir-L" },
            new() { ItemId = "f-4", StoredDirectoryId = " ", ParentDirectoryID = null },
        };
        var query = new GetFilesInfoRequest { Page = 1, PageSize = 4 };
        _fileRepository
            .Setup(r => r.GetFilesInfoAsync<GetFile, GetFilesInfoRequest>(query))
            .ReturnsAsync((items.AsQueryable(), 9L));

        var response = await CreateSut().GetFilesInfoAsync(query);

        response.TotalCount.Should().Be(9);
        response.Data!.Select(f => f.ItemId).Should().Equal("f-3", "f-1", "f-2", "f-4");
        response.Data!.Select(f => f.ParentDirectoryID).Should().Equal("dir-A", "dir-B", "dir-L", null);
        _fileRepository.Verify(r => r.GetFilesInfoAsync<GetFile, GetFilesInfoRequest>(query), Times.Once);
    }

    [Fact]
    public async Task GetFilesInfo_keeps_a_null_page_null_C12()
    {
        Impersonate();
        var query = new GetFilesInfoRequest { Page = 0, PageSize = 10 };
        _fileRepository
            .Setup(r => r.GetFilesInfoAsync<GetFile, GetFilesInfoRequest>(query))
            .ReturnsAsync(((IQueryable<GetFile>?)null, 0L));

        var response = await CreateSut().GetFilesInfoAsync(query);

        response.Data.Should().BeNull();
        response.TotalCount.Should().Be(0);
    }

    // get-file / get-files: the repository's resolved value reaches the caller (H9, H11, H12)

    private void GivenStoredFile(string? verificationStatus, long? version = null)
    {
        var aggregate = new BsonDocument
        {
            { "_id", "file-1" },
            { "VersionId", "version-1" },
            { "MaxVersion", 1L },
            { "StorageKey", "Private/file-1/version-1/a.txt" },
            { "SizeInBytes", 42L },
            { "FileVerificationStatus", verificationStatus is null ? BsonNull.Value : new BsonString(verificationStatus) },
        };
        var response = new FileResponse { ItemId = "file-1", Name = "a.txt", ParentDirectoryID = "dir-A" };
        _fileRepository
            .Setup(r => r.GetRequiredFiles(It.IsAny<IEnumerable<string>>(), version))
            .Returns(([aggregate], [response]));
        _fileRepository
            .Setup(r => r.GetFileByItemIdAsync("file-1"))
            .ReturnsAsync(new File { ItemId = "file-1", Name = "a.txt", DirectoryId = "dir-A" });
    }

    [Fact]
    public async Task GetFile_returns_the_resolved_parent_for_a_ready_file_H9()
    {
        GivenStoredFile(verificationStatus: null);

        var result = await CreateSut().GetUrlForDownloadFileAsync(new GetFileRequest { FileId = "file-1" });

        result!.IsSuccess.Should().BeTrue();
        result.Url.Should().Be("https://provider/file-1");
        result.ParentDirectoryID.Should().Be("dir-A");
    }

    [Fact]
    public async Task GetFile_with_a_version_returns_the_same_parent_H11()
    {
        GivenStoredFile(verificationStatus: null, version: 2);

        var result = await CreateSut().GetUrlForDownloadFileAsync(new GetFileRequest { FileId = "file-1", Version = 2 });

        result!.ParentDirectoryID.Should().Be("dir-A");
        _fileRepository.Verify(r => r.GetRequiredFiles(It.Is<IEnumerable<string>>(ids => ids.Single() == "file-1"), 2), Times.Once);
    }

    [Theory]
    [InlineData("Quarantined")]
    [InlineData("Rejected")]
    public async Task GetFile_keeps_the_parent_when_the_url_is_withheld_H12(string status)
    {
        GivenStoredFile(verificationStatus: status);

        var result = await CreateSut().GetUrlForDownloadFileAsync(new GetFileRequest { FileId = "file-1" });

        result!.Url.Should().BeEmpty();
        result.ParentDirectoryID.Should().Be("dir-A");
        _storageService.Verify(s => s.GetDownloadUrlAsync(It.IsAny<DownloadUrlRequest>()), Times.Never);
    }

    [Fact]
    public async Task GetFiles_returns_the_resolved_parent_H9()
    {
        GivenStoredFile(verificationStatus: null);

        var result = await CreateSut().GetMultipleUrlsForDownloadFilesAsync(new GetFilesRequest { FileIds = ["file-1"] });

        result.Should().ContainSingle().Which.ParentDirectoryID.Should().Be("dir-A");
    }

    [Fact]
    public async Task GetFile_with_an_empty_id_returns_the_existing_error_unchanged_C7_E8()
    {
        var result = await CreateSut().GetUrlForDownloadFileAsync(new GetFileRequest { FileId = "" });

        result!.IsSuccess.Should().BeFalse();
        result.Errors.Should().ContainKey("empty_file_id").WhoseValue.Should().Be("file_id_should_not_be_empty");
        _fileRepository.Verify(r => r.GetRequiredFiles(It.IsAny<IEnumerable<string>>(), It.IsAny<long?>()), Times.Never);
    }
}
