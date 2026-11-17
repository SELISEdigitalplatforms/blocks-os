using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Composition.Logic;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.ResponseModel;
using Configuration.DomainService.Notification.Push;
using Configuration.DomainService.Notification.Services;
using FluentAssertions;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using MongoDB.Driver;
using Moq;

namespace Api.Tests.Logic;

/// <summary>
/// Phase 5, Task 19: logic's CloudConfiguration and Identifier copies are gone; logic uses os's services. The fixtures in
/// <c>Logic/Fixtures</c> were recorded from the old logic code (Logic.CloudConfiguration and Logic.Identifier as they were
/// at the cut-off, run on the same seed) just before those projects were deleted. These tests check the service and
/// adapter level: the logic endpoints are not served until stage B2.
/// </summary>
public class DedupeParityTests : IClassFixture<MongoIntegrationFixture>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly MongoIntegrationFixture _mongo;

    public DedupeParityTests(MongoIntegrationFixture mongo) => _mongo = mongo;

    private static JsonNode? Fixture(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Logic", "Fixtures", name + ".json")));

    private static void ShouldMatch(object? actual, string fixture)
    {
        var actualNode = JsonSerializer.SerializeToNode(actual, Web);
        var expected = Fixture(fixture);
        JsonNode.DeepEquals(actualNode, expected).Should().BeTrue(
            $"{fixture}.json is what the old logic code answered.\nExpected: {expected?.ToJsonString()}\nActual:   {actualNode?.ToJsonString()}");
    }

    private static List<NotificationConfiguration> Seed() =>
    [
        new() { ItemId = "n-1", Name = "alpha", ChannelToNotify = NotifierTypes.SignalR, NotificationType = NotificationReceiverTypes.UserSpecificReceiverType, NotifyMethod = "ReceiveNotification", EnablePersistence = true, CreatedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), CreatedBy = "seed" },
        new() { ItemId = "n-2", Name = "beta", ChannelToNotify = NotifierTypes.SignalR, NotificationType = NotificationReceiverTypes.UserSpecificReceiverType, NotifyMethod = "ReceiveNotification", EnablePersistence = false, IsBuiltIn = true, CreatedDate = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), CreatedBy = "seed" },
        new() { ItemId = "n-3", Name = "gamma", ChannelToNotify = NotifierTypes.SignalR, NotificationType = NotificationReceiverTypes.UserSpecificReceiverType, NotifyMethod = "ReceiveNotification", EnablePersistence = true, IsDisabled = true, CreatedDate = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), CreatedBy = "seed" },
    ];

    private static Mock<IBlocksSecret> Secret()
    {
        var secret = new Mock<IBlocksSecret>();
        secret.SetupGet(s => s.DatabaseConnectionString).Returns("mongodb://unused");
        return secret;
    }

    private static InMemoryKeyValueStore SeededKv()
    {
        var kv = new InMemoryKeyValueStore();
        foreach (var c in Seed())
        {
            kv.SetAsync("notification-config:" + c.Name, c).GetAwaiter().GetResult();
        }

        return kv;
    }

    // ---- notification configuration endpoints ----

    [Fact]
    public async Task Gets_and_Get_on_the_old_collection_answer_what_logic_answered()
    {
        using var ctx = new IntegrationContext(MongoIntegrationFixture.NewTenantId());
        await _mongo.Collection<NotificationConfiguration>("NotificationConfigurations").InsertManyAsync(Seed());
        var reader = new LogicNotificationReader(_mongo.DbContextProvider, Secret().Object, new InMemoryKeyValueStore());

        ShouldMatch(await reader.GetsAsync(new GetNotificationConfigurationsRequest { Page = 0, PageSize = 2 }), "notification-gets-legacy-page0size2");
        ShouldMatch(await reader.GetAsync("n-2"), "notification-get-legacy-n2");
        ShouldMatch(await reader.GetAsync("nope"), "notification-get-legacy-missing");
    }

    [Fact]
    public async Task Gets_and_Get_on_the_key_value_store_answer_what_logic_answered()
    {
        using var fresh = new MongoIntegrationFixture();
        using var ctx = new IntegrationContext(MongoIntegrationFixture.NewTenantId());
        var reader = new LogicNotificationReader(fresh.DbContextProvider, Secret().Object, SeededKv());

        ShouldMatch(await reader.GetsAsync(new GetNotificationConfigurationsRequest { Page = 0, PageSize = 0 }), "notification-gets-kv-all");
        ShouldMatch(await reader.GetAsync("n-3"), "notification-get-kv-n3");
    }

    [Fact]
    public void The_logic_shape_of_os_Get_has_no_push_fields_and_equals_the_recorded_answer()
    {
        var stored = Fixture("notification-get-legacy-n2").Deserialize<NotificationConfiguration>(Web)!;
        var detail = NotificationConfigurationDetail.From(stored, null);
        detail.PushPlatforms = ["web"];
        detail.PushOptions = new NotificationPushOptions { WebLink = "https://x" };

        var shaped = LogicNotificationConfigurationMapper.ToLogicShape(detail);

        shaped.GetType().Should().Be(typeof(NotificationConfiguration));
        var keys = JsonSerializer.SerializeToNode(shaped, Web)!.AsObject().Select(p => p.Key).ToList();
        keys.Should().NotContain("pushPlatforms").And.NotContain("pushOptions");
        ShouldMatch(shaped, "notification-get-legacy-n2");
    }

    [Fact]
    public async Task An_impersonated_read_hits_BlocksRootDb()
    {
        var kv = new Mock<IKeyValueStore>();
        kv.Setup(k => k.GetByPrefixAsync<NotificationConfiguration>(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Seed());
        var provider = new Mock<IDbContextProvider>();
        var rootDb = _mongo.Client.GetDatabase("root_" + Guid.NewGuid().ToString("N")[..8]);
        provider.Setup(p => p.GetDatabase("mongodb://unused", "BlocksRootDb", It.IsAny<bool>())).Returns(rootDb);
        var reader = new LogicNotificationReader(provider.Object, Secret().Object, kv.Object);

        try
        {
            using var ctx = new BlocksTestContext(tenantId: "project-1", impersonated: true, originalTenantId: "root");
            var response = await reader.GetsAsync(new GetNotificationConfigurationsRequest { Page = 0, PageSize = 10 });

            response.Configurations.Should().HaveCount(3, "the root database has no old collection, so the key-value rows answer");
            provider.Verify(p => p.GetDatabase("mongodb://unused", "BlocksRootDb", It.IsAny<bool>()), Times.Once);
            provider.Verify(p => p.GetDatabase(), Times.Never);
            kv.Verify(k => k.GetByPrefixAsync<NotificationConfiguration>("notification-config:", false, It.IsAny<CancellationToken>()), Times.Once,
                "key-value rows of the root tenant (impersonated: false)");
        }
        finally
        {
            await _mongo.Client.DropDatabaseAsync(rootDb.DatabaseNamespace.DatabaseName);
        }
    }

    [Fact]
    public async Task A_caller_who_is_not_impersonating_reads_the_tenant_database_and_its_key_value_rows()
    {
        var kv = new Mock<IKeyValueStore>();
        kv.Setup(k => k.GetByPrefixAsync<NotificationConfiguration>(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Seed());
        var provider = new Mock<IDbContextProvider>();
        using var fresh = new MongoIntegrationFixture();
        provider.Setup(p => p.GetDatabase()).Returns(fresh.Database);
        var reader = new LogicNotificationReader(provider.Object, Secret().Object, kv.Object);

        using var ctx = new BlocksTestContext(tenantId: "project-1");
        await reader.GetAsync("n-1");

        provider.Verify(p => p.GetDatabase("mongodb://unused", "BlocksRootDb", It.IsAny<bool>()), Times.Never);
        kv.Verify(k => k.GetByPrefixAsync<NotificationConfiguration>("notification-config:", true, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---- Project/Get ----

    private static Tenant Tenant(string id) => new()
    {
        TenantId = id, Name = "Alpha", ItemId = "p-1", TenantGroupId = "g-1", Environment = "dev", Applications = [],
        DbConnectionString = "unused", IsDisabled = false,
        JwtTokenParameters = new JwtTokenParameters { PublicCertificatePassword = "", PrivateCertificatePassword = "", IssueDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
        CreatedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), CreatedBy = "owner",
    };

    private static (Mock<IProjectRepository> Repository, Mock<IProjectManagementService> Service) Project()
    {
        var repository = new Mock<IProjectRepository>();
        repository.Setup(r => r.GetByTenantIdAsync("tenant-a")).ReturnsAsync(Tenant("tenant-a"));
        var service = new Mock<IProjectManagementService>();
        service.Setup(s => s.GetAsync()).ReturnsAsync(new GetProjectResponse
        {
            Data = new GetProjectResponseData
            {
                TenantSlug = "dENC", Name = "Alpha", Applications = [], TenantId = "tenant-a", TenantGroupId = "g-1", Environment = "dev",
                ItemId = "p-1", CreatedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), CreatedBy = "owner",
                CookieDomain = "", IsThirdPartyJwtEnabled = true,
            }
        });
        return (repository, service);
    }

    [Fact]
    public async Task Project_Get_for_an_unknown_project_keeps_its_status_and_body()
    {
        var (repository, service) = Project();
        using var ctx = new IntegrationContext("tenant-missing");

        var response = await LogicProjectGet.GetAsync(repository.Object, service.Object);

        // The old code answered 200 with this body (an errors entry); os's service would throw (a 500).
        ShouldMatch(response, "project-get-missing");
        service.Verify(s => s.GetAsync(), Times.Never);
    }

    [Fact]
    public async Task Project_Get_without_a_context_keeps_its_body()
    {
        var (repository, service) = Project();
        BlocksContext.ClearContext();

        ShouldMatch(await LogicProjectGet.GetAsync(repository.Object, service.Object), "project-get-no-context");
    }

    [Fact]
    public async Task Project_Get_for_a_known_project_has_the_fields_logic_answered()
    {
        var (repository, service) = Project();
        using var ctx = new IntegrationContext("tenant-a");

        var response = await LogicProjectGet.GetAsync(repository.Object, service.Object);

        var node = JsonSerializer.SerializeToNode(response, Web)!;
        node["data"]!.AsObject().ContainsKey("isThirdPartyJwtEnabled").Should().BeFalse("os added it after logic's copy was made");
        // organizationId comes from the context of the recording run (an IntegrationContext of the same tenant id).
        var expected = Fixture("project-get-ok")!;
        node["data"]!["organizationId"] = expected["data"]!["organizationId"]!.DeepClone();
        JsonNode.DeepEquals(node, expected).Should().BeTrue($"Expected: {expected.ToJsonString()}\nActual: {node.ToJsonString()}");
    }

    // ---- service connection string ----

    [Fact]
    public void A_legacy_connection_string_cipher_decrypts_to_the_same_value_with_os_EncryptionHelper()
    {
        var cipher = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Logic", "Fixtures", "service-connection-string.txt")).Trim();

        EncryptionHelper.Decrypt(cipher, "fixture-salt")
            .Should().Be("Endpoint=sb://example.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=s3cr3t");
        EncryptionHelper.TryDecrypt(cipher, "fixture-salt", out var plain).Should().BeTrue();
        plain.Should().StartWith("Endpoint=sb://");
        EncryptionHelper.TryDecrypt(cipher, "another-salt", out _).Should().BeFalse("a wrong salt is safe: the service then tries the next one");
    }
}
