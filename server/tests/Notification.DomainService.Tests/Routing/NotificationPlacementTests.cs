using Blocks.Genesis;
using Moq;
using DomainService.Configuration.Services;
using DomainService.Notification;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Mail.DomainService.MailboxSync;
using Blocks.Genesis.Entities.Logic;
using Blocks.Genesis.Entities.Os;

namespace Notification.DomainService.Tests.Routing;

/// <summary>
/// Moved in Task 26 from the cut-off <c>Routing/NotificationPlacementTests</c> (5 cases). Four are unchanged but for
/// namespaces. The fifth (<c>ManagedServiceAndMailboxOperations_KeepTheirSelectedTenant</c>, now
/// <c>MailboxOperations_KeepTheirSelectedTenant</c>) keeps its mailbox half on <see cref="MailBoxSyncRepository"/> (the old <c>MailRepository</c>);
/// its managed-service half read logic's own copy of <c>ServiceManagementRepository</c>, which is deleted (Identifier
/// dedupe): logic's tenant-placed service read is pinned by <c>Api.Tests/Logic/IdentifierParityTests</c>
/// (<c>GetAllServicesAsync_*</c>).
/// </summary>
public class NotificationPlacementTests : IDisposable
{
    private static readonly InboxViewer Viewer = new("same-user", [], null);
    private readonly TenantPlacementFixture _fixture = new();
    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task NotificationListingAndReadStatus_UseOnlyTheResolvedTenantDatabase()
    {
        TestBlocksContext.Set("dev", "same-user");
        var repository = new NotificationRepository(_fixture.Provider, _fixture.Secret, NullLogger<NotificationRepository>.Instance, new PassThroughBlocksDataAccess());
        var collectionName = "OfflineNotifications";
        await _fixture.Dev.GetCollection<OfflineNotification>(collectionName).InsertManyAsync(
        [
            new OfflineNotification
            {
                Id = "dev-old", Payload = new PayloadData { UserId = "same-user" },
                ReadByUserIds = [], CreatedTime = DateTime.UtcNow.AddMinutes(-1)
            },
            new OfflineNotification
            {
                Id = "dev-new", Payload = new PayloadData { UserId = "same-user" },
                ReadByUserIds = [], CreatedTime = DateTime.UtcNow
            }
        ]);
        await _fixture.Main.GetCollection<OfflineNotification>(collectionName).InsertOneAsync(new OfflineNotification
        {
            Id = "root-note", Payload = new PayloadData { UserId = "same-user" },
            ReadByUserIds = [], CreatedTime = DateTime.UtcNow
        });

        var page = await repository.GetNotificationsAsync(new GetNotificationsRequest { Page = 0, PageSize = 1 }, Viewer);
        Assert.Equal("dev-new", Assert.Single(page.Notifications).Id);
        Assert.Equal(2, page.TotalNotificationsCount);
        Assert.Equal(2, page.UnReadNotificationsCount);
        var secondPage = await repository.GetNotificationsAsync(new GetNotificationsRequest { Page = 1, PageSize = 1 }, Viewer);
        Assert.Equal("dev-old", Assert.Single(secondPage.Notifications).Id);

        await repository.MarkAsReadAsync(Viewer, "dev-new");
        var devNew = await _fixture.Dev.GetCollection<OfflineNotification>(collectionName)
            .Find(n => n.Id == "dev-new").SingleAsync();
        Assert.Contains("same-user", devNew.ReadByUserIds);

        await repository.MarkAllAsReadAsync(Viewer);
        var devOld = await _fixture.Dev.GetCollection<OfflineNotification>(collectionName)
            .Find(n => n.Id == "dev-old").SingleAsync();
        Assert.Contains("same-user", devOld.ReadByUserIds);
        Assert.Equal(0, await _fixture.Main.GetCollection<OfflineNotification>(collectionName)
            .CountDocumentsAsync(n => n.ReadByUserIds.Contains("same-user")));
    }

    [Fact]
    public async Task SharedRepositories_ConstructWithoutContext_AndKeepConcurrentTenantWritesSeparate()
    {
        TestBlocksContext.Clear();
        var configuration = new ConfigurationRepository(_fixture.Provider, _fixture.Secret, NullLogger<ConfigurationRepository>.Instance, new Mock<IKeyValueStore>().Object);
        var notifications = new NotificationRepository(_fixture.Provider, _fixture.Secret, NullLogger<NotificationRepository>.Instance, new PassThroughBlocksDataAccess());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Write(string tenant)
        {
            TestBlocksContext.Set(tenant);
            await gate.Task;
            for (var i = 0; i < 12; i++)
            {
                await configuration.SaveAsync(new NotificationConfiguration { ItemId = "same-" + i, Name = tenant });
                await notifications.SaveAsync(new NotificationConfiguration { ItemId = "same-" + i, Name = tenant }, "RoutingNotifications");
            }
        }
        var dev = Write("dev");
        var other = Write("other");
        gate.SetResult();
        await Task.WhenAll(dev, other);
        foreach (var tenant in new[] { "dev", "other" })
        {
            TestBlocksContext.Set(tenant);
            Assert.Equal(tenant, (await configuration.GetByIdAsync("same-0")).Name);
            foreach (var name in new[] { "NotificationConfigurations", "RoutingNotifications" })
            {
                var collection = _fixture.Provider.GetDatabase(tenant).GetCollection<NotificationConfiguration>(name);
                Assert.Equal(12, await collection.CountDocumentsAsync(c => c.Name == tenant));
                Assert.Equal(0, await collection.CountDocumentsAsync(c => c.Name != tenant));
                Assert.Equal(0, await _fixture.Main.GetCollection<NotificationConfiguration>(name).CountDocumentsAsync(c => true));
            }
        }
    }

    [Fact]
    public async Task Configuration_FollowsRefreshedTenantPlacement_OnTheSameRepository()
    {
        TestBlocksContext.Set("dev");
        var repository = new ConfigurationRepository(_fixture.Provider, _fixture.Secret, NullLogger<ConfigurationRepository>.Instance, new Mock<IKeyValueStore>().Object);
        var oldDatabase = _fixture.Dev;
        await repository.SaveAsync(new NotificationConfiguration { ItemId = "same", Name = "before" });
        _fixture.Tenants.Setup(t => t.GetTenantDatabaseConnectionString("dev"))
            .Returns((_fixture.Other.DatabaseNamespace.DatabaseName, _fixture.Secret.OtherDatabaseConnectionString));
        await repository.SaveAsync(new NotificationConfiguration { ItemId = "same", Name = "after" });
        Assert.Equal("after", (await repository.GetByIdAsync("same")).Name);
        Assert.Equal("before", (await oldDatabase.GetCollection<NotificationConfiguration>("NotificationConfigurations")
            .Find(c => c.ItemId == "same").SingleAsync()).Name);
    }

    [Fact]
    public async Task MissingContext_RejectsConfigurationWrites_WithoutCreatingRootRecords()
    {
        TestBlocksContext.Clear();
        var repository = new ConfigurationRepository(_fixture.Provider, _fixture.Secret, NullLogger<ConfigurationRepository>.Instance, new Mock<IKeyValueStore>().Object);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SaveAsync(new NotificationConfiguration { ItemId = "missing" }));
        Assert.Equal(0, await _fixture.Main.GetCollection<NotificationConfiguration>("NotificationConfigurations").CountDocumentsAsync(c => true));
    }

    [Fact]
    public async Task MailboxOperations_KeepTheirSelectedTenant()
    {
        var mailbox = new MailBoxSyncRepository(_fixture.Provider, _fixture.Secret, new PassThroughBlocksDataAccess());
        await Task.WhenAll(new[] { "dev", "other" }.Select(async tenant =>
        {
            TestBlocksContext.Set(tenant);
            await mailbox.InsertAsync(new MailBoxEntity { ItemId = "same", MessageId = tenant }, tenant);
            Assert.True(await mailbox.ExistsAsync(tenant, tenant));
            Assert.False(await mailbox.ExistsAsync(tenant == "dev" ? "other" : "dev", tenant));
        }));
        Assert.Equal(0, await _fixture.Main.GetCollection<MailBoxEntity>("MailBoxEntitys").CountDocumentsAsync(m => true));
    }
}
