using System.Globalization;
using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Tests.Infrastructure;
using DomainService.Configuration;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Storage.DomainService.Entities;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using Storage.DomainService.Storage.ZipDownload;
using Storage.DomainService.Utilities;
using File = Blocks.Genesis.Entities.Data.File;

namespace Storage.DomainService.Tests;

/// <summary>
/// The content of an SFTP version lies at its StorageKey, <c>{tenantId}/{fileId}/{version}/{name}</c>. Renames and copies
/// keep the key and move no bytes, so downloads must follow it and a delete must keep what a copy still uses.
/// </summary>
public sealed class FileManagementServiceSftpContentTests : IDisposable
{
    private readonly StorageConfiguration _configuration = new()
    {
        Name = "Sftp", StorageStrategy = "SftpStorage", SftpSecretKey = AesEncryptionHelper.GenerateAesKey(),
    };
    private readonly Dictionary<string, File> _files = [];
    private readonly List<FileVersion> _versions = [];
    private readonly List<string> _read = [];
    private readonly List<string> _deleted = [];
    private readonly HashSet<string> _failingDeletes = [];
    private readonly Mock<IFileVersionRepository> _versionRepository = new();
    private readonly string _tenant;

    public FileManagementServiceSftpContentTests()
    {
        BlocksTestContext.Set();
        _tenant = Blocks.Genesis.BlocksContext.GetContext()!.TenantId;
    }

    public void Dispose() => BlocksTestContext.Clear();

    private FileManagementService CreateSut()
    {
        var files = new Mock<IFileRepository>();
        files.Setup(r => r.GetFileByItemIdAsync(It.IsAny<string>())).ReturnsAsync((string id) => _files.GetValueOrDefault(id)!);
        files.Setup(r => r.DeleteFileAsync(It.IsAny<File>())).Callback((File f) => _files.Remove(f.ItemId)).Returns(Task.CompletedTask);

        _versionRepository.Setup(r => r.GetFileVersions(It.IsAny<string>())).Returns((string id) => Of(id));
        _versionRepository.Setup(r => r.GetVersionKeysAsync(It.IsAny<string>())).ReturnsAsync((string id) => Of(id));
        _versionRepository
            .Setup(r => r.GetKeysReferencedByOtherFilesAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>()))
            .ReturnsAsync((string id, IReadOnlyCollection<string> keys) =>
                _versions.Where(v => v.FileId != id && keys.Contains(v.StorageKey)).Select(v => v.StorageKey!).Distinct().ToList());
        _versionRepository.Setup(r => r.DeleteFileVersionsAsync(It.IsAny<string>()))
            .Callback((string id) => _versions.RemoveAll(v => v.FileId == id)).Returns(Task.CompletedTask);

        var storage = new Mock<IStorageService>();
        storage.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync((string name, string? tenant, string? file, string? version) =>
            {
                _read.Add($"{tenant}/{file}/{version}/{name}");
                return new MemoryStream([1]);
            });
        storage.Setup(s => s.DeleteFileAsync(It.IsAny<string>())).ReturnsAsync((string path) =>
        {
            _deleted.Add(path);
            return !_failingDeletes.Contains(path);
        });

        var factory = new Mock<IStorageServiceFactory>();
        factory.Setup(f => f.GetStorageService(It.IsAny<StorageConfiguration>())).Returns(storage.Object);
        var configurations = new Mock<IStorageConfigurationProvider>();
        configurations.Setup(p => p.GetByNameAsync("Sftp", It.IsAny<CancellationToken>())).ReturnsAsync(_configuration);
        var access = new Mock<IObjectAccessResolver>();
        access.Setup(r => r.ResolveAsync(It.IsAny<ObjectResourceDescriptor>(), It.IsAny<ObjectPermission>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        return new FileManagementService(
            files.Object, factory.Object, _versionRepository.Object, configurations.Object, Mock.Of<IFileDirectoryRepository>(),
            Mock.Of<IValidator<GetPreSignedUrlForUploadRequest>>(), Mock.Of<IValidator<LocalStorageUploadRequest>>(),
            Mock.Of<IValidator<UpdateFileRequest>>(), Mock.Of<Blocks.Genesis.IMessageClient>(), access.Object,
            Mock.Of<IObjectAccessRepository>(), new UploadKeyRouter(), Mock.Of<IUploadVerificationService>(),
            NullLogger<FileManagementService>.Instance);
    }

    private List<FileVersion> Of(string fileId) => _versions.Where(v => v.FileId == fileId).ToList();

    /// <summary>A file whose versions are numbered from 1 and store these keys, without the leading tenant.</summary>
    private void Given(string id, string name, params string?[] keys)
    {
        _files[id] = new File { ItemId = id, Name = name, TenantId = _tenant, ConfigurationName = "Sftp" };
        for (var i = 0; i < keys.Length; i++)
        {
            _versions.Add(FileVersion.CreateNew(id, i + 1, new FileVersionOptions
            {
                ItemId = $"{id}-v{i + 1}", TenantId = _tenant, Language = "en", StorageKey = keys[i] is { } key ? $"{_tenant}/{key}" : null,
            }));
        }
    }

    private Task<DownloadFileResponse> DownloadAsync(string id, long? version = null)
    {
        var signature = JsonSerializer.Serialize(new SignatureString
        {
            ItemId = id, FileVersion = version, ConfiguratioName = "Sftp", ProjectKey = _tenant, AccessModifier = "Private",
            ExpiryUtc = DateTime.UtcNow.AddMinutes(5).ToString("o", CultureInfo.InvariantCulture),
        });
        return CreateSut().DownloadFileFromLocalStorageAsync(new DownloadFileRequest
        {
            ConfigurationName = "Sftp", Signature = AesEncryptionHelper.Encrypt(signature, _configuration.SftpSecretKey),
        });
    }

    private Task<BaseResponse> DeleteAsync(string id) =>
        CreateSut().DeleteFileAsync(new DeleteFileRequest { FileId = id, Permanent = true });

    private IEnumerable<string> Paths(params string[] paths) => paths.Select(p => $"{_tenant}/{p}");

    [Fact]
    public async Task A_renamed_file_is_read_from_where_it_was_stored_and_gets_its_current_name()
    {
        Given("F1", "renamed.txt", "F1/1/a.txt", "F1/1/a.txt");

        var response = await DownloadAsync("F1");

        response.IsSuccess.Should().BeTrue();
        response.FileName.Should().Be("renamed.txt");
        _read.Should().Equal(Paths("F1/1/a.txt"));
        _versionRepository.Verify(r => r.GetFileVersions("F1"), Times.Once);
        _versionRepository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task A_copy_is_read_from_the_file_it_was_copied_from()
    {
        Given("F2", "a.txt", "F1/1/a.txt");

        (await DownloadAsync("F2")).FileId.Should().Be("F2");
        _read.Should().Equal(Paths("F1/1/a.txt"));
    }

    [Theory]
    [InlineData(null, "F1/2/b.txt")]
    [InlineData(2L, "F1/2/b.txt")]
    [InlineData(1L, "F1/1/a.txt")]
    public async Task Each_version_is_read_under_the_name_it_was_uploaded_with(long? version, string expected)
    {
        Given("F1", "a.txt", "F1/1/a.txt", "F1/2/b.txt");

        await DownloadAsync("F1", version);

        _read.Should().Equal(Paths(expected));
    }

    [Fact]
    public async Task An_older_version_without_a_key_uses_the_files_current_values()
    {
        Given("F1", "a.txt", [null]);

        await DownloadAsync("F1");

        _read.Should().Equal(Paths("F1/1/a.txt"));
    }

    [Theory]
    [InlineData("other-tenant/F9/1/a.txt")]
    [InlineData("{0}/../F9/1")]
    [InlineData("{0}/F1/a.txt")]
    [InlineData("Private/F1/V1/a.txt")]
    public async Task A_key_that_is_not_a_path_of_this_project_is_never_sent_to_the_server(string key)
    {
        Given("F1", "a.txt", [null]);
        _versions[0].StorageKey = string.Format(CultureInfo.InvariantCulture, key, _tenant);

        var download = await DownloadAsync("F1");
        var delete = await DeleteAsync("F1");

        download.Errors.Should().Equal(new Dictionary<string, string> { ["download_from_sftp_server"] = "file_download_failed_from_sftp_server" });
        _read.Should().BeEmpty();
        delete.IsSuccess.Should().BeTrue();
        _deleted.Should().Equal(Paths("F1"));
    }

    [Theory]
    [InlineData("F1/1/a.txt", "F1/1/a.txt")]
    [InlineData(null, "F2/3/renamed.txt")]
    public async Task A_zip_reads_the_stored_key_and_falls_back_for_an_older_version(string? key, string expected)
    {
        await using var stream = await CreateSut().OpenZipSourceAsync(new ZipSourceFile
        {
            FileId = "F2", Name = "renamed.txt", VersionNo = 3, TenantId = _tenant, StorageKey = key is null ? null : $"{_tenant}/{key}",
        }, _configuration, CancellationToken.None);

        stream.Should().NotBeNull();
        _read.Should().Equal(Paths(expected));
    }

    [Fact]
    public async Task Deleting_a_file_nobody_shares_removes_its_folder()
    {
        Given("F1", "a.txt", "F1/1/a.txt", "F1/2/a.txt");

        await DeleteAsync("F1");

        _deleted.Should().Equal(Paths("F1"));
        _files.Should().NotContainKey("F1");
    }

    [Fact]
    public async Task Deleting_the_original_keeps_only_what_the_copy_uses_and_the_last_copy_removes_it()
    {
        Given("F1", "a.txt", "F1/1/a.txt", "F1/2/a.txt");
        Given("F2", "a.txt", "F1/1/a.txt");

        await DeleteAsync("F1");

        _deleted.Should().Equal(Paths("F1/2"));
        _files.Keys.Should().Equal("F2");
        await DownloadAsync("F2");
        _read.Should().Equal(Paths("F1/1/a.txt"));

        _deleted.Clear();
        await DeleteAsync("F2");

        _deleted.Should().Equal(Paths("F1/1", "F2"));
        _files.Should().BeEmpty();
    }

    [Fact]
    public async Task Deleting_a_copy_leaves_the_original_alone()
    {
        Given("F1", "a.txt", "F1/1/a.txt");
        Given("F2", "a.txt", "F1/1/a.txt", "F2/2/a.txt");

        await DeleteAsync("F2");

        _deleted.Should().Equal(Paths("F2"));
        _files.Keys.Should().Equal("F1");
    }

    [Fact]
    public async Task A_failed_delete_keeps_the_rows_so_it_can_be_repeated()
    {
        Given("F2", "a.txt", "F1/1/a.txt");
        _failingDeletes.UnionWith(Paths("F1/1"));

        await DeleteAsync("F2");
        _files.Should().ContainKey("F2");
        _versions.Should().HaveCount(1);

        _failingDeletes.Clear();
        await DeleteAsync("F2");
        _files.Should().BeEmpty();
    }

    [Fact]
    public async Task A_delete_of_200_versions_adds_two_queries()
    {
        Given("F1", "a.txt", Enumerable.Range(1, 200).Select(i => $"F1/{i}/a.txt").ToArray());

        await DeleteAsync("F1");

        _versionRepository.Verify(r => r.GetVersionKeysAsync("F1"), Times.Once);
        _versionRepository.Verify(r => r.GetKeysReferencedByOtherFilesAsync("F1", It.IsAny<IReadOnlyCollection<string>>()), Times.Once);
        _deleted.Should().Equal(Paths("F1"));
    }
}
