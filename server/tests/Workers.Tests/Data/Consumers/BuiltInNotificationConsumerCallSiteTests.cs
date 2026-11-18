using Blocks.Notifications;
using Data.Worker.Consumers.Schemas;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Notifications;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using FluentAssertions;
using FluentValidation.Results;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Storage.DomainService.Entities;
using Storage.DomainService.Enums;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using DomainService.Storage.Dms;
using Workers.Tests.DataHost.Infrastructure;
using BlocksTestContext = Workers.Tests.DataHost.Infrastructure.BlocksTestContext;

namespace Workers.Tests.DataHost;

/// <summary>The default-directories consumer sends its built-in config once, to the right user, and a sender that fails changes nothing.</summary>
[Collection("ContextSerial")]
public class BuiltInNotificationConsumerCallSiteTests
{
    private readonly Mock<IBuiltInNotificationSender> _sender = new();
    private readonly List<BuiltInPayloadNotification> _sent = [];

    public BuiltInNotificationConsumerCallSiteTests()
    {
        BlocksTestContext.Set(userId: "user-1", tenantId: "tenant-1");
        _sender.Setup(s => s.SendAsync(It.IsAny<BuiltInPayloadNotification>()))
            .Callback<BuiltInPayloadNotification>(_sent.Add).ReturnsAsync(true);
    }

    // data-storage-directories-failed
    [Fact]
    public async Task DefaultDirectories_FailureNotifiesTheContextUser()
    {
        var repo = new Mock<IFileDirectoryRepository>();
        repo.Setup(r => r.GetByConfigurationNameAsync("Azure", It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("db down"));
        var consumer = new CreateDefaultDirectoryEventConsumer(NullLogger<CreateDefaultDirectoryEventConsumer>.Instance, repo.Object, _sender.Object);

        var act = () => consumer.Consume(new CreateDefaultDirectoryEvent { ItemId = "i1", ConfigurationName = "Azure", StorageStrategy = "S", ProjectKey = "p1" });

        await act.Should().NotThrowAsync();
        var n = _sent.Single();
        n.ConfigurationName.Should().Be("data-storage-directories-failed");
        n.TenantId.Should().Be("tenant-1");
        n.UserIds.Should().Equal("user-1");
    }

    [Fact]
    public async Task DefaultDirectories_SuccessSendsNothing()
    {
        var repo = new Mock<IFileDirectoryRepository>();
        repo.Setup(r => r.GetByConfigurationNameAsync("Azure", It.IsAny<CancellationToken>())).ReturnsAsync(new List<FileDirectory>());
        var consumer = new CreateDefaultDirectoryEventConsumer(NullLogger<CreateDefaultDirectoryEventConsumer>.Instance, repo.Object, _sender.Object);

        await consumer.Consume(new CreateDefaultDirectoryEvent { ItemId = "i1", ConfigurationName = "Azure", StorageStrategy = "S", ProjectKey = "p1" });

        _sent.Should().BeEmpty();
    }

}
