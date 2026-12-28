using Blocks.Genesis.Entities.Data;
using DomainService.Storage;
using DomainService.Storage.Services;
using DomainService.Storage.Validators;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Storage.DomainService.Services;

namespace Storage.DomainService.Tests;

/// <summary>
/// Every part of an SFTP path (project, file id, version, name) must be one path segment. Anything else is refused with a
/// warning before a connection is opened. An accepted path reaches the closed port here, so it is logged as an error.
/// </summary>
public class SftpStoragePathTests
{
    private readonly List<LogLevel> _levels = [];
    private readonly SftpStorageService _sut;

    public SftpStoragePathTests()
    {
        var logger = new Mock<ILogger<SftpStorageService>>();
        logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        logger.Setup(l => l.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(new InvocationAction(i => _levels.Add((LogLevel)i.Arguments[0])));
        var storage = new StorageConfiguration { Host = "127.0.0.1", Port = "1", UserName = "user", Password = "password", RemoteBasePath = "/data" };
        _sut = new SftpStorageService(new ConfigurationBuilder().Build(), storage, logger.Object);
    }

    private static FormFile AnyFile() => new(new MemoryStream([1]), 0, 1, "file", "a.txt");

    [Theory]
    [InlineData("a.txt", "p", "../other", "1")]
    [InlineData("a.txt", "p", "..", "1")]
    [InlineData("a.txt", "p", "", "1")]
    [InlineData("a.txt", "p", "x\\..\\y", "1")]
    [InlineData("a.txt", "..", "i", "1")]
    [InlineData("a.txt", "p", "i", "..")]
    [InlineData("../a.txt", "p", "i", "1")]
    [InlineData("sub/a.txt", "p", "i", "1")]
    [InlineData("", "p", "i", "1")]
    public async Task An_upload_or_download_outside_the_files_folder_is_refused_without_connecting(string name, string project, string item, string version)
    {
        (await _sut.UploadFileToSftpAsync(name, project, item, version, AnyFile())).Should().BeFalse();
        (await _sut.DownloadFileAsync(name, project, item, version)).Should().BeNull();

        _levels.Should().Equal(LogLevel.Warning, LogLevel.Warning);
    }

    [Theory]
    [InlineData("a.txt", "p", "invoice-2026.1")]
    [InlineData("/a.txt", "p", "i")]
    [InlineData("a..b.txt", "p", "i")]
    [InlineData("old\\name.txt", "p", "i")]
    [InlineData("a.txt", "", "i")]
    public async Task A_normal_or_older_name_and_id_is_still_accepted(string name, string project, string item)
    {
        await _sut.UploadFileToSftpAsync(name, project, item, "1", AnyFile());
        await _sut.DownloadFileAsync(name, project, item, "1");

        _levels.Should().Equal(LogLevel.Error, LogLevel.Error);
    }

    [Theory]
    [InlineData("p/..")]
    [InlineData("p/")]
    [InlineData("..")]
    [InlineData("p/../other")]
    [InlineData("p/i/..")]
    [InlineData("p/i/1/a.txt")]
    [InlineData("")]
    public async Task A_delete_that_does_not_name_one_file_is_refused_without_connecting(string path)
    {
        (await _sut.DeleteFileAsync(path)).Should().BeFalse();

        _levels.Should().Equal(LogLevel.Warning);
    }

    [Theory]
    [InlineData("p/i")]
    [InlineData("p/i/1")]
    [InlineData("i")]
    [InlineData("/i")]
    public async Task A_delete_of_one_file_is_still_accepted(string path)
    {
        await _sut.DeleteFileAsync(path);

        _levels.Should().Equal(LogLevel.Error);
    }

    private static async Task<IEnumerable<string>> InvalidPropertiesAsync(string name, string? itemId)
    {
        var validator = new LocalStorageUploadRequestValidator(Mock.Of<IFileDirectoryRepository>());
        var result = await validator.ValidateAsync(new LocalStorageUploadRequest { Name = name, ItemId = itemId, File = AnyFile() });
        return result.Errors.Select(e => e.PropertyName);
    }

    [Theory]
    [InlineData("a.txt", "../other", "ItemId")]
    [InlineData("a.txt", "..", "ItemId")]
    [InlineData("../a.txt", "file-1", "Name")]
    public async Task The_upload_request_reports_the_invalid_field(string name, string itemId, string property) =>
        (await InvalidPropertiesAsync(name, itemId)).Should().Equal(property);

    [Theory]
    [InlineData("a.txt", null)]
    [InlineData("a.txt", "")]
    [InlineData("a.txt", "invoice-2026.1")]
    [InlineData("/a.txt", "file-1")]
    [InlineData("Icon\r.png", "file-1")]
    public async Task A_normal_or_older_upload_request_stays_valid(string name, string? itemId) =>
        (await InvalidPropertiesAsync(name, itemId)).Should().BeEmpty();
}
