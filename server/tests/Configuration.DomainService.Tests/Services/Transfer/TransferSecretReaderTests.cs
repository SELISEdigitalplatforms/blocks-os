using System.Text.Json.Nodes;
using Blocks.Secrets;
using Configuration.DomainService.Notification.Push;
using Configuration.DomainService.Notification.Push.Transfer;
using Configuration.DomainService.Storage.Repositories;
using Configuration.DomainService.Storage.Transfer;
using Configuration.DomainService.Webhooks;
using Configuration.DomainService.Webhooks.Transfer;
using DomainService.Configuration;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>The webhook signing secret read in the source for "Copy secrets".</summary>
public sealed class WebhookSecretReaderTests
{
    private readonly Mock<IWebhookRepository> _webhooks = new();
    private readonly Mock<ISecretService> _secrets = new();

    public WebhookSecretReaderTests()
    {
        _webhooks.Setup(w => w.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new WebhookEntry { Id = "w1", Name = "Billing", SecretRef = "s1" },
            new WebhookEntry { Id = "w2", Name = "Audit", SecretRef = "locked" },
        ]);
        _secrets.Setup(s => s.GetValueAsync("s1", It.IsAny<CancellationToken>())).ReturnsAsync("signing-1");
        _secrets.Setup(s => s.GetValueAsync("locked", It.IsAny<CancellationToken>())).ThrowsAsync(new SecretStateException("locked", "read"));
    }

    private WebhookSecretReader Sut() => new(_webhooks.Object, _secrets.Object);

    [Fact]
    public async Task Reads_each_webhooks_secret_by_name()
    {
        var values = await Sut().ReadAsync(
        [
            new JsonObject { ["name"] = " billing " },
            new JsonObject { ["name"] = "Audit" },
            new JsonObject { ["name"] = "Other" },
        ], CancellationToken.None);

        values.Should().HaveCount(3);
        values[0].Should().Equal(new Dictionary<string, string> { ["secret"] = "signing-1" });
        values[1].Should().BeEmpty();
        values[2].Should().BeEmpty();
    }

    [Fact]
    public void A_new_webhook_needs_a_secret()
    {
        Sut().NeedsSecretToCreate(new JsonObject { ["name"] = "x" }).Should().BeTrue();
    }
}

/// <summary>The push service-account key read in the source for "Copy secrets".</summary>
public sealed class PushSettingsSecretReaderTests
{
    private readonly Mock<IPushSettingsRepository> _records = new();
    private readonly Mock<IPushSecretWriter> _writer = new();
    private readonly Mock<ISecretService> _secrets = new();
    private PushSettingsRecord? _record = new() { Enabled = true, SecretId = "s1" };

    public PushSettingsSecretReaderTests()
    {
        _records.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _record);
        _secrets.Setup(s => s.GetValueAsync("s1", It.IsAny<CancellationToken>())).ReturnsAsync("{\"key\":1}");
        _secrets.Setup(s => s.GetValueAsync("by-name", It.IsAny<CancellationToken>())).ReturnsAsync("{\"old\":1}");
    }

    private PushSettingsSecretReader Sut() => new(_records.Object, _writer.Object, _secrets.Object);

    [Fact]
    public async Task Reads_the_stored_key()
    {
        var values = await Sut().ReadAsync([new JsonObject { ["enabled"] = true }], CancellationToken.None);

        values.Should().ContainSingle().Which.Should().Equal(new Dictionary<string, string> { ["serviceAccountJson"] = "{\"key\":1}" });
    }

    [Fact]
    public async Task A_record_saved_before_secret_ids_finds_the_key_by_name()
    {
        _record = new PushSettingsRecord { KeyUploadedAt = DateTime.UnixEpoch };
        _writer.Setup(w => w.FindIdByNameAsync(_record.SecretName, It.IsAny<CancellationToken>())).ReturnsAsync("by-name");

        var values = await Sut().ReadAsync([new JsonObject()], CancellationToken.None);

        values.Should().ContainSingle().Which.Should().Equal(new Dictionary<string, string> { ["serviceAccountJson"] = "{\"old\":1}" });
    }

    [Fact]
    public async Task No_key_here_reads_nothing()
    {
        _record = new PushSettingsRecord();

        var values = await Sut().ReadAsync([new JsonObject()], CancellationToken.None);

        values.Should().ContainSingle().Which.Should().BeEmpty();
        _secrets.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("""{"enabled":true,"platforms":{"android":true,"ios":true,"web":false}}""", true)]
    [InlineData("""{"enabled":false,"platforms":{"android":false,"ios":false,"web":true}}""", true)]
    [InlineData("""{"enabled":false,"platforms":{"android":true,"ios":true,"web":false}}""", false)]
    public void New_settings_need_the_key_when_push_or_web_is_on(string json, bool needed)
    {
        Sut().NeedsSecretToCreate(JsonNode.Parse(json)!.AsObject()).Should().Be(needed);
    }
}

/// <summary>Storage credentials read in the source for "Copy secrets": only the ones the provider needs.</summary>
public sealed class StorageConfigSecretReaderTests
{
    private readonly Mock<IStorageConfigurationRepository> _repository = new();
    private readonly Mock<ISecretService> _secrets = new();

    public StorageConfigSecretReaderTests()
    {
        _repository.Setup(r => r.GetByNameAsync("Files")).ReturnsAsync(new StoredStorageConfiguration(
            new StorageSettings { Name = "Files", StorageStrategy = "AWS", AccessKeySecretId = "a1", SecretKeySecretId = "k1", ConnectionStringSecretId = "c1" },
            null));
        _repository.Setup(r => r.GetByNameAsync("Old")).ReturnsAsync(new StoredStorageConfiguration(
            new StorageSettings { Name = "Old", StorageStrategy = "Azure" },
            new StorageSecretValues { ConnectionString = "legacy-conn" }));
        _secrets.Setup(s => s.GetValueAsync("a1", It.IsAny<CancellationToken>())).ReturnsAsync("access-1");
        _secrets.Setup(s => s.GetValueAsync("k1", It.IsAny<CancellationToken>())).ReturnsAsync("secret-1");
    }

    private StorageConfigSecretReader Sut() => new(_repository.Object, _secrets.Object);

    [Fact]
    public async Task Reads_the_credentials_of_each_configurations_provider()
    {
        var values = await Sut().ReadAsync(
        [
            new JsonObject { ["name"] = "Files", ["storageStrategy"] = "AWS" },
            new JsonObject { ["name"] = "Old", ["storageStrategy"] = "Azure" },
            new JsonObject { ["name"] = "Missing", ["storageStrategy"] = "Azure" },
        ], CancellationToken.None);

        values.Should().HaveCount(3);
        values[0].Should().BeEquivalentTo(new Dictionary<string, string> { ["accessKey"] = "access-1", ["secretKey"] = "secret-1" });
        values[1].Should().Equal(new Dictionary<string, string> { ["connectionString"] = "legacy-conn" });
        values[2].Should().BeEmpty();
        _secrets.Verify(s => s.GetValueAsync("c1", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("Azure", true)]
    [InlineData("AWS", true)]
    [InlineData("S3Compatible", true)]
    [InlineData("SftpStorage", true)]
    [InlineData("Local", false)]
    public void A_new_configuration_needs_its_providers_credentials(string strategy, bool needed)
    {
        Sut().NeedsSecretToCreate(new JsonObject { ["name"] = "x", ["storageStrategy"] = strategy }).Should().Be(needed);
    }
}
