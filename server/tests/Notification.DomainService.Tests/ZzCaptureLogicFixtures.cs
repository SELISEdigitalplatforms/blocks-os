using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Blocks.TestSupport;
using CloudConfiguration.DomainService.Notification.RequestModel;
using CloudConfiguration.DomainService.Shared.Services;
using global::DomainService.Projects;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;

namespace Notification.DomainService.Tests;

/// <summary>TEMPORARY: records what the old logic code (Logic.CloudConfiguration, Logic.Identifier) answers. Deleted with those projects.</summary>
public class ZzCaptureLogicFixtures : IClassFixture<MongoIntegrationFixture>
{
    private readonly MongoIntegrationFixture _mongo;
    public ZzCaptureLogicFixtures(MongoIntegrationFixture mongo) => _mongo = mongo;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string Dir => Environment.GetEnvironmentVariable("CAPTURE_DIR")!;

    private static void Write(string name, object? value) =>
        File.WriteAllText(Path.Combine(Dir, name + ".json"), JsonSerializer.Serialize(value, Json));

    private static List<NotificationConfiguration> Seed() =>
    [
        new() { ItemId = "n-1", Name = "alpha", ChannelToNotify = NotifierTypes.SignalR, NotificationType = NotificationReceiverTypes.UserSpecificReceiverType, NotifyMethod = "ReceiveNotification", EnablePersistence = true, CreatedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), CreatedBy = "seed" },
        new() { ItemId = "n-2", Name = "beta", ChannelToNotify = NotifierTypes.SignalR, NotificationType = NotificationReceiverTypes.UserSpecificReceiverType, NotifyMethod = "ReceiveNotification", EnablePersistence = false, IsBuiltIn = true, CreatedDate = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), CreatedBy = "seed" },
        new() { ItemId = "n-3", Name = "gamma", ChannelToNotify = NotifierTypes.SignalR, NotificationType = NotificationReceiverTypes.UserSpecificReceiverType, NotifyMethod = "ReceiveNotification", EnablePersistence = true, IsDisabled = true, CreatedDate = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), CreatedBy = "seed" },
    ];

    [Fact]
    public async Task Capture()
    {
        // Notification configs: the legacy collection path and the key-value path.
        var secret = new Mock<IBlocksSecret>();
        secret.SetupGet(s => s.DatabaseConnectionString).Returns("mongodb://unused");
        using (new IntegrationContext(MongoIntegrationFixture.NewTenantId()))
        {
            await _mongo.Collection<NotificationConfiguration>("NotificationConfigurations").InsertManyAsync(Seed());
            var legacy = new ConfigurationRepository(_mongo.DbContextProvider, secret.Object, new InMemoryKeyValueStore());
            Write("notification-gets-legacy-page0size2", await legacy.GetNotificationConfigurationsAsync(new GetNotificationConfigurationsRequest { Page = 0, PageSize = 2 }));
            Write("notification-get-legacy-n2", await legacy.GetNotificationConfigurationByIdAsync("n-2"));
            Write("notification-get-legacy-missing", await legacy.GetNotificationConfigurationByIdAsync("nope"));
        }

        var kv = new InMemoryKeyValueStore();
        foreach (var c in Seed())
        {
            await kv.SetAsync("notification-config:" + c.Name, c);
        }

        var fresh = new MongoIntegrationFixture();
        try
        {
            using var _ = new IntegrationContext(MongoIntegrationFixture.NewTenantId());
            var viaKv = new ConfigurationRepository(fresh.DbContextProvider, secret.Object, kv);
            Write("notification-gets-kv-all", await viaKv.GetNotificationConfigurationsAsync(new GetNotificationConfigurationsRequest { Page = 0, PageSize = 0 }));
            Write("notification-get-kv-n3", await viaKv.GetNotificationConfigurationByIdAsync("n-3"));
        }
        finally
        {
            fresh.Dispose();
        }

        // Project/Get: success, project missing, no context.
        var tenant = new Tenant { TenantId = "tenant-a", Name = "Alpha", ItemId = "p-1", TenantGroupId = "g-1", Environment = "dev", Applications = [], DbConnectionString = "unused", JwtTokenParameters = new JwtTokenParameters { PublicCertificatePassword = "", PrivateCertificatePassword = "", IssueDate = new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc) }, IsDisabled = false, CreatedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), CreatedBy = "owner" };
        var repo = new Mock<global::DomainService.Projects.IProjectRepository>();
        repo.Setup(r => r.GetByTenantIdAsync("tenant-a")).ReturnsAsync(tenant);
        repo.Setup(r => r.GetBlocksGuidAsync("g-1")).ReturnsAsync(new global::DomainService.Shared.BlocksGuid { TenantGroupId = "g-1", EncodedValue = "ENC" });
        var service = new ProjectManagementService(repo.Object);

        BlocksContext.ClearContext();
        Write("project-get-no-context", await service.GetAsync());
        using (new IntegrationContext("tenant-missing"))
        {
            Write("project-get-missing", await service.GetAsync());
        }

        using (new IntegrationContext("tenant-a"))
        {
            Write("project-get-ok", await service.GetAsync());
        }

        // Legacy connection-string cipher text from the old helper (the IV is random, so the value is recorded).
        File.WriteAllText(Path.Combine(Dir, "service-connection-string.txt"),
            global::DomainService.Shared.EncryptionHelper.Encrypt("Endpoint=sb://example.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=s3cr3t", "fixture-salt"));
    }
}
