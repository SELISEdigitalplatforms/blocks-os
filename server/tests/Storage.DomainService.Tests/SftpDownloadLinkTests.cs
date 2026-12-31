using System.Globalization;
using System.Text.Json;
using System.Web;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Tests.Infrastructure;
using DomainService.Configuration;
using DomainService.Storage;
using DomainService.Storage.Services;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Storage.DomainService.Entities;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using Storage.DomainService.Utilities;
using File = Blocks.Genesis.Entities.Data.File;

namespace Storage.DomainService.Tests;

/// <summary>
/// An SFTP download link must be opened with the configuration it was created for. A project can have several, each with
/// its own signing key; without the name in the link the first one is used and refuses the signature.
/// </summary>
public sealed class SftpDownloadLinkTests : IDisposable
{
    private readonly List<StorageConfiguration> _configurations = [Sftp("First"), Sftp("Second"), Sftp("Client A & B/#1")];
    private readonly Mock<IStorageServiceFactory> _storageServiceFactory = new();
    private readonly string _tenantId;
    private AccessModifier _fileAccess = AccessModifier.Private;
    private bool _fileInTrash;
    private bool _callerMayDownload = true;

    public SftpDownloadLinkTests()
    {
        BlocksTestContext.Set();
        _tenantId = Blocks.Genesis.BlocksContext.GetContext()!.TenantId;
    }

    public void Dispose() => BlocksTestContext.Clear();

    private static StorageConfiguration Sftp(string name) => new()
    {
        Name = name, StorageStrategy = "SftpStorage", Host = "127.0.0.1", Port = "1", UserName = "user", Password = "password",
        RemoteBasePath = "/data", SftpSecretKey = AesEncryptionHelper.GenerateAesKey(),
    };

    private async Task<string> CreateLinkAsync(StorageConfiguration configuration, AccessModifier access = AccessModifier.Private)
    {
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DownloadFilesControllerUrl"] = "https://os.test/api/files/DownloadFile" })
            .Build();
        var link = await new SftpStorageService(settings, configuration, Mock.Of<ILogger<SftpStorageService>>())
            .GetDownloadUrlAsync(new DownloadUrlRequest
            {
                ItemId = "file-1", FileVersion = 1, ConfigurationName = configuration.Name, ProjectKey = _tenantId,
                AccessModifier = access, ExpiryDuration = access == AccessModifier.Public ? TimeSpan.Zero : TimeSpan.FromMinutes(5),
            });
        return link!.Url;
    }

    private FileManagementService CreateSut()
    {
        var files = new Mock<IFileRepository>();
        files.Setup(r => r.GetFileByItemIdAsync("file-1"))
            .ReturnsAsync(() => new File { ItemId = "file-1", Name = "a.txt", TenantId = _tenantId, AccessModifier = _fileAccess, IsArchived = _fileInTrash });
        var versions = new Mock<IFileVersionRepository>();
        versions.Setup(r => r.GetFileVersions("file-1"))
            .Returns([FileVersion.CreateNew("file-1", 1, new FileVersionOptions { ItemId = "v1", TenantId = _tenantId, Language = "en" })]);
        var configurations = new Mock<IStorageConfigurationProvider>();
        configurations.Setup(p => p.GetByNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, CancellationToken _) => _configurations.FirstOrDefault(c => c.Name == name));
        configurations.Setup(p => p.GetByStrategyAsync("SftpStorage", It.IsAny<CancellationToken>())).ReturnsAsync(_configurations[0]);
        var access = new Mock<IObjectAccessResolver>();
        access.Setup(r => r.ResolveAsync(It.IsAny<ObjectResourceDescriptor>(), It.IsAny<ObjectPermission>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _callerMayDownload);
        var storage = new Mock<IStorageService>();
        storage.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(() => new MemoryStream([1]));
        _storageServiceFactory.Setup(f => f.GetStorageService(It.IsAny<StorageConfiguration>())).Returns(storage.Object);

        return new FileManagementService(
            files.Object, _storageServiceFactory.Object, versions.Object, configurations.Object, Mock.Of<IFileDirectoryRepository>(),
            Mock.Of<IValidator<GetPreSignedUrlForUploadRequest>>(), Mock.Of<IValidator<LocalStorageUploadRequest>>(),
            Mock.Of<IValidator<UpdateFileRequest>>(), Mock.Of<Blocks.Genesis.IMessageClient>(), access.Object,
            Mock.Of<IObjectAccessRepository>(), new UploadKeyRouter(), Mock.Of<IUploadVerificationService>(),
            NullLogger<FileManagementService>.Instance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_link_is_opened_with_the_configuration_it_was_created_for(int index)
    {
        var configuration = _configurations[index];
        var query = HttpUtility.ParseQueryString(new Uri(await CreateLinkAsync(configuration)).Query);

        // The same names the download endpoint binds.
        var response = await CreateSut().DownloadFileFromLocalStorageAsync(new DownloadFileRequest
        {
            ConfigurationName = query[nameof(DownloadFileRequest.ConfigurationName)],
            Signature = query[nameof(DownloadFileRequest.Signature)],
            XBlocksKey = query["x-blocks-key"],
        });

        response.Errors.Should().BeNullOrEmpty();
        response.IsSuccess.Should().BeTrue();
        _storageServiceFactory.Verify(f => f.GetStorageService(configuration), Times.Once);
    }

    private Task<DownloadFileResponse> OpenAsync(string signature) =>
        CreateSut().DownloadFileFromLocalStorageAsync(new DownloadFileRequest { ConfigurationName = "First", Signature = signature });

    /// <summary>A signature as links had it before they were authenticated.</summary>
    private string LegacySignature(AccessModifier access, string itemId = "file-1", TimeSpan? lifetime = null) =>
        AesEncryptionHelper.Encrypt(
            JsonSerializer.Serialize(new SignatureString
            {
                ItemId = itemId, FileVersion = 1, ConfiguratioName = "First", ProjectKey = _tenantId, AccessModifier = access.ToString(),
                ExpiryUtc = DateTime.UtcNow.Add(lifetime ?? TimeSpan.FromMinutes(5)).ToString("o", CultureInfo.InvariantCulture),
            }),
            _configurations[0].SftpSecretKey);

    private void RefusedAsWrongSignature(DownloadFileResponse response)
    {
        response.IsSuccess.Should().BeFalse();
        response.FileStream.Should().BeNull();
        response.Errors.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("signature", "wrong_signature"));
        _storageServiceFactory.Verify(f => f.GetStorageService(It.IsAny<StorageConfiguration>()), Times.Never);
    }

    private async Task<DownloadFileResponse> OpenPublicAsync(string link)
    {
        var query = HttpUtility.ParseQueryString(new Uri(link).Query);
        return await CreateSut().DownloadPublicFileAsync(new DownloadFileRequest
        {
            ConfigurationName = query[nameof(DownloadFileRequest.ConfigurationName)], Signature = query[nameof(DownloadFileRequest.Signature)],
        });
    }

    private void NotFound(DownloadFileResponse response)
    {
        response.FileStream.Should().BeNull();
        response.Errors.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("file", "not_found"));
        _storageServiceFactory.Verify(f => f.GetStorageService(It.IsAny<StorageConfiguration>()), Times.Never);
    }

    [Fact]
    public async Task A_public_file_has_a_link_that_opens_without_a_login()
    {
        _fileAccess = AccessModifier.Public;
        _callerMayDownload = false; // nobody is signed in
        var link = await CreateLinkAsync(_configurations[1], AccessModifier.Public);

        new Uri(link).AbsolutePath.Should().Be("/api/files/public-file");
        var response = await OpenPublicAsync(link);

        response.IsSuccess.Should().BeTrue();
        response.FileName.Should().Be("a.txt");
        _storageServiceFactory.Verify(f => f.GetStorageService(_configurations[1]), Times.Once);
    }

    [Fact]
    public async Task A_private_file_keeps_the_link_that_needs_a_login()
    {
        var link = await CreateLinkAsync(_configurations[0]);

        new Uri(link).AbsolutePath.Should().Be("/api/files/downloadfile");
        NotFound(await OpenPublicAsync(link));
    }

    [Theory]
    [InlineData(AccessModifier.Private, false)]
    [InlineData(AccessModifier.Public, true)]
    public async Task A_public_link_stops_when_the_file_becomes_private_or_goes_to_the_trash(AccessModifier access, bool inTrash)
    {
        var link = await CreateLinkAsync(_configurations[0], AccessModifier.Public);
        _fileAccess = access;
        _fileInTrash = inTrash;

        NotFound(await OpenPublicAsync(link));
    }

    [Fact]
    public async Task Without_a_login_only_the_current_signed_links_open()
    {
        _fileAccess = AccessModifier.Public;
        var signature = HttpUtility.ParseQueryString(new Uri(await CreateLinkAsync(_configurations[0], AccessModifier.Public)).Query)["signature"]!;
        var changed = signature[..^2] + (signature[^2] == 'A' ? 'B' : 'A') + signature[^1];

        foreach (var request in new[]
        {
            new DownloadFileRequest { ConfigurationName = "First", Signature = LegacySignature(AccessModifier.Public) },
            new DownloadFileRequest { ConfigurationName = "First", Signature = changed },
            new DownloadFileRequest { ConfigurationName = "Second", Signature = signature },
            new DownloadFileRequest { ConfigurationName = "Unknown", Signature = signature },
            new DownloadFileRequest { Signature = signature },
            new DownloadFileRequest { ConfigurationName = "First" },
        })
        {
            NotFound(await CreateSut().DownloadPublicFileAsync(request));
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.1)]
    [InlineData(0.5)]
    [InlineData(0.9)]
    public async Task A_changed_link_is_refused(double position)
    {
        _fileAccess = AccessModifier.Public;
        var signature = HttpUtility.ParseQueryString(new Uri(await CreateLinkAsync(_configurations[0])).Query)[nameof(DownloadFileRequest.Signature)]!;
        var changed = signature.ToCharArray();
        var index = 3 + (int)((signature.Length - 4) * position);
        changed[index] = changed[index] == 'A' ? 'B' : 'A';

        RefusedAsWrongSignature(await OpenAsync(new string(changed)));
    }

    [Fact]
    public async Task An_older_link_to_a_public_file_still_opens()
    {
        _fileAccess = AccessModifier.Public;

        // Links to public files were created with no lifetime, and it was never checked.
        (await OpenAsync(LegacySignature(AccessModifier.Public, lifetime: TimeSpan.Zero))).IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(AccessModifier.Private, "file-1")]
    [InlineData(AccessModifier.Public, "file-1")]
    [InlineData(AccessModifier.Public, "no-such-file")]
    [InlineData(AccessModifier.Public, "")]
    public async Task An_older_link_opens_no_other_file_whatever_it_says(AccessModifier claimed, string itemId) =>
        RefusedAsWrongSignature(await OpenAsync(LegacySignature(claimed, itemId)));

    [Theory]
    [InlineData("v2.")]
    [InlineData("v2.AAAA")]
    [InlineData("v2.not base64!")]
    [InlineData("garbage")]
    public async Task A_malformed_link_is_refused(string signature) => RefusedAsWrongSignature(await OpenAsync(signature));

    [Fact]
    public void A_link_that_names_another_configuration_is_refused() =>
        FileManagementService.ValidateAccess(_tenantId, "Second", new SignatureString { ConfiguratioName = "First", AccessModifier = "Public" }, out var error)
            .Should().BeFalse(error.message);
}
