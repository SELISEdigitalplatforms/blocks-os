using Blocks.Genesis.Entities.Data;
using DomainService.Storage.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using DomainService.Storage;
using Microsoft.Extensions.Logging;
using Moq;

namespace Storage.DomainService.Tests;

/// <summary>
/// SftpStorageService reports failures through its <see cref="ILogger{T}"/>, never the console, and logs only the
/// exception type: an SSH.NET message can carry the host, the user or the server's reply.
/// </summary>
public class SftpStorageServiceLoggingTests
{
    private const string Password = "sftp-pa55word";

    private static (SftpStorageService Service, List<(LogLevel Level, string Message, Exception? Exception)> Entries) Create()
    {
        var entries = new List<(LogLevel, string, Exception?)>();
        var logger = new Mock<ILogger<SftpStorageService>>();
        logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        logger.Setup(l => l.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(new InvocationAction(i =>
            {
                var formatter = i.Arguments[4];
                var message = (string)formatter.GetType().GetMethod("Invoke")!.Invoke(formatter, [i.Arguments[2], i.Arguments[3]])!;
                entries.Add(((LogLevel)i.Arguments[0], message, (Exception?)i.Arguments[3]));
            }));

        // Port 1 on loopback: the connection is refused at once.
        var storage = new StorageConfiguration { Host = "127.0.0.1", Port = "1", UserName = "sftp-user", Password = Password };
        var service = new SftpStorageService(new ConfigurationBuilder().Build(), storage, logger.Object);
        return (service, entries);
    }

    private static async Task<string> WithConsoleCapturedAsync(Func<Task> act)
    {
        var console = new StringWriter();
        var previous = Console.Out;
        Console.SetOut(console);
        try
        {
            await act();
        }
        finally
        {
            Console.SetOut(previous);
        }

        return console.ToString();
    }

    [Fact]
    public async Task A_failed_upload_download_and_delete_are_logged_as_errors_with_the_exception_type_only()
    {
        var (service, entries) = Create();
        var file = new FormFile(new MemoryStream([1, 2, 3]), 0, 3, "file", "a.txt");

        var console = await WithConsoleCapturedAsync(async () =>
        {
            (await service.UploadFileToSftpAsync("a.txt", "p", "i", "v", file)).Should().BeFalse();
            (await service.DownloadFileAsync("a.txt", "p", "i", "v")).Should().BeNull();
            (await service.DeleteFileAsync("p/i")).Should().BeFalse();
        });

        console.Should().NotContain("failed");
        entries.Where(e => e.Level == LogLevel.Error).Should().HaveCount(3);
        entries.Should().OnlyContain(e => e.Exception == null, "the exception (and its message) is never logged");
        entries.Should().OnlyContain(e => !e.Message.Contains(Password) && !e.Message.Contains("sftp-user") && !e.Message.Contains("127.0.0.1"));
        entries.Should().OnlyContain(e => e.Message.Contains("Exception"), "the exception type names the failure");
    }

    [Fact]
    public async Task A_missing_project_key_is_a_warning()
    {
        var (service, entries) = Create();

        (await service.DownloadFileAsync("a.txt")).Should().BeNull();

        entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task The_factory_builds_the_service_with_the_logger_constructor()
    {
        var logger = new Mock<ILogger<SftpStorageService>>();
        logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton(logger.Object)
            .BuildServiceProvider();
        var storage = new StorageConfiguration
        {
            StorageStrategy = "sftpstorage", Host = "127.0.0.1", Port = "1", UserName = "sftp-user", Password = Password,
        };

        var service = new StorageServiceFactory(services).GetStorageService(storage);
        (await service.DeleteFileAsync("p/i")).Should().BeFalse();

        logger.Invocations.Should().Contain(i => i.Method.Name == "Log", "the factory picked the logger constructor");
    }
}
