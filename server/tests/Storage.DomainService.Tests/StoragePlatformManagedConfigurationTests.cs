using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DomainService.Configuration;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using DataGateway.DomainService.Tests.Infrastructure;

namespace Storage.DomainService.Tests;

/// <summary>
/// A project's platform-managed storage row (as project setup now copies it: settings only, no secret): at use, the
/// provider and credentials are the root tenant's row of the same name, read in the root tenant; the expiry, size and
/// upload settings are the project's. Rows in real throwaway Mongo (one database for the project, one for root),
/// secrets in the tenant-scoped <see cref="FakeSecretService"/>.
/// </summary>
[Collection("Mongo")]
public class StoragePlatformManagedConfigurationTests
{
    private const string ProjectTenant = "project-tenant";
    private const string RootTenant = "root-tenant";
    private const string RootConn = "DefaultEndpointsProtocol=https;AccountName=root;AccountKey=RootConnValue==";
    private const string OwnConn = "DefaultEndpointsProtocol=https;AccountName=own;AccountKey=OwnConnValue==";

    private readonly IMongoDatabase _projectDb;
    private readonly IMongoDatabase _rootDb;
    private readonly FakeSecretService _secrets = new();
    private readonly Mock<IConfigurationRepository> _legacy = new(MockBehavior.Strict);
    private readonly RecordingLoggerProvider _logs = new();
    private readonly MongoKeyValueStore _kv;

    public StoragePlatformManagedConfigurationTests(MongoFixture fixture)
    {
        _projectDb = fixture.CreateDatabase();
        _rootDb = fixture.CreateDatabase();
        var dbProvider = new Mock<IDbContextProvider>();
        dbProvider.Setup(p => p.GetDatabase()).Returns(_projectDb);
        _kv = new MongoKeyValueStore(dbProvider.Object, Mock.Of<IBlocksSecret>());
        BlocksTestContext.Set(tenantId: ProjectTenant, userId: "user-1");
    }

    private sealed class FixedPlatform(string? rootTenantId, IMongoDatabase rootDb) : IPlatformStorageSource
    {
        public string? RootTenantId => rootTenantId;

        public StorageConfigScope? RootScope() => rootTenantId is null ? null : StorageConfigScope.ForDatabase(rootTenantId, rootDb);
    }

    private StorageConfigScope RootScope => StorageConfigScope.ForDatabase(RootTenant, _rootDb);

    private StorageConfigurationStore Store() =>
        new(_kv, StorageConfigurationStoreTests.Accessor(_secrets), _logs.CreateLogger<StorageConfigurationStore>());

    private StorageConfigurationProvider Provider(string? rootTenantId = RootTenant) =>
        new(_kv, _legacy.Object, StorageConfigurationStoreTests.Accessor(_secrets), _logs.CreateLogger<StorageConfigurationProvider>(),
            new FixedPlatform(rootTenantId, _rootDb));

    private static StorageSettings RootRow() => new()
    {
        Name = "Default", StorageStrategy = "Azure", UploadUrlExpirySeconds = 600, DownloadUrlExpirySeconds = 300,
        MaxFileSizeInBytes = 15_000_000,
    };

    /// <summary>The project's copy as project setup writes it.</summary>
    private Task CopyToProjectAsync(int? maxFileSize = null) =>
        Store().CreateIfAbsentAsync(
            PlatformCopy(maxFileSize), secrets: null, StorageConfigScope.ForDatabase(ProjectTenant, _projectDb));

    private static StorageSettings PlatformCopy(int? maxFileSize) => new()
    {
        Name = "Default", StorageStrategy = "Azure", MaxFileSizeInBytes = maxFileSize, IsPlatformManaged = true,
        UploadCompletionRequiredFor = ["Public"],
    };

    private void LogsHoldNoValue()
    {
        foreach (var log in _logs.Logs)
            log.AllText().Should().NotContainAny(RootConn, OwnConn);
    }

    // ---------------- reader ----------------

    [Fact]
    public async Task PlatformRow_UsesTheRootRowAndItsSecret_ReadInTheRootTenant_WithTheProjectsLimits()
    {
        await Store().SaveAsync(RootRow(), new StorageSecretValues { ConnectionString = RootConn }, RootScope);
        await CopyToProjectAsync(maxFileSize: 1234);
        _secrets.Calls.Clear();

        var config = await Provider().GetByNameAsync("Default");

        config.Should().NotBeNull();
        config!.StorageStrategy.Should().Be("Azure");
        config.ConnectionString.Should().Be(RootConn);
        config.MaxFileSizeInBytes.Should().Be(1234);
        config.UploadUrlExpirySeconds.Should().BeNull("the project's limits apply, not root's");
        config.UploadCompletionRequiredFor.Should().Equal(AccessModifier.Public);
        _secrets.Calls.Where(c => c.Op == "GetValue").Should().ContainSingle().Which.Tenant.Should().Be(RootTenant);
        _legacy.VerifyNoOtherCalls();
        LogsHoldNoValue();
    }

    [Fact]
    public async Task PlatformRow_ItemIdAndNameAreTheProjects()
    {
        var root = await Store().SaveAsync(RootRow(), new StorageSecretValues { ConnectionString = RootConn }, RootScope);
        await CopyToProjectAsync();
        var projectRow = await Store().GetSettingsAsync("Default");

        var config = await Provider().GetByNameAsync("Default");

        config!.ItemId.Should().Be(projectRow!.ItemId).And.NotBe(root.ItemId);
        config.Name.Should().Be("Default");
    }

    [Fact]
    public async Task PlatformRow_RootTenantNotConfigured_IsNotUsable_AndLogged()
    {
        await CopyToProjectAsync();

        (await Provider(rootTenantId: null).GetByNameAsync("Default")).Should().BeNull();

        _logs.Logs.Should().Contain(l => l.Message.Contains("platform-row-unusable") && l.Message.Contains("RootTenantIdNotConfigured"));
        _legacy.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PlatformRow_NoRootRow_IsNotUsable_AndLogged()
    {
        await CopyToProjectAsync();

        (await Provider().GetByNameAsync("Default")).Should().BeNull();

        _logs.Logs.Should().Contain(l => l.Message.Contains("platform-row-unusable") && l.Message.Contains("NoRootRow"));
        _secrets.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task PlatformRow_WithoutAPlatformSource_IsNotUsable()
    {
        await CopyToProjectAsync();
        var provider = new StorageConfigurationProvider(
            _kv, _legacy.Object, StorageConfigurationStoreTests.Accessor(_secrets), _logs.CreateLogger<StorageConfigurationProvider>());

        (await provider.GetByNameAsync("Default")).Should().BeNull();
    }

    [Fact]
    public async Task TheRootTenant_ReadsItsOwnRow()
    {
        BlocksTestContext.Set(tenantId: RootTenant, userId: "user-1");
        await Store().SaveAsync(RootRow(), new StorageSecretValues { ConnectionString = RootConn });

        var config = await Provider().GetByNameAsync("Default");

        config!.ConnectionString.Should().Be(RootConn);
        config.MaxFileSizeInBytes.Should().Be(15_000_000);
    }

    [Fact]
    public async Task OwnRow_IsReadInTheProjectAsBefore()
    {
        await Store().SaveAsync(RootRow(), new StorageSecretValues { ConnectionString = RootConn }, RootScope);
        await Store().SaveAsync(new StorageSettings { Name = "Default", StorageStrategy = "Azure" }, new StorageSecretValues { ConnectionString = OwnConn });
        _secrets.Calls.Clear();

        var config = await Provider().GetByNameAsync("Default");

        config!.ConnectionString.Should().Be(OwnConn);
        _secrets.Calls.Where(c => c.Op == "GetValue").Should().OnlyContain(c => c.Tenant == ProjectTenant);
    }

    // ---------------- writer: the mark through a console save ----------------

    [Fact]
    public async Task SettingsOnlySave_KeepsThePlatformMark()
    {
        await Store().SaveAsync(RootRow(), new StorageSecretValues { ConnectionString = RootConn }, RootScope);
        await CopyToProjectAsync();

        await Store().SaveAsync(new StorageSettings { Name = "Default", StorageStrategy = "Azure", MaxFileSizeInBytes = 999 }, secrets: null);

        var row = await Store().GetSettingsAsync("Default");
        row!.IsPlatformManaged.Should().BeTrue();
        row.MaxFileSizeInBytes.Should().Be(999);
        (await Provider().GetByNameAsync("Default"))!.ConnectionString.Should().Be(RootConn);
    }

    [Fact]
    public async Task SaveWithItsOwnCredential_EndsThePlatformMark()
    {
        await Store().SaveAsync(RootRow(), new StorageSecretValues { ConnectionString = RootConn }, RootScope);
        await CopyToProjectAsync();

        await Store().SaveAsync(new StorageSettings { Name = "Default", StorageStrategy = "Azure" }, new StorageSecretValues { ConnectionString = OwnConn });

        (await Store().GetSettingsAsync("Default"))!.IsPlatformManaged.Should().BeFalse();
        (await Provider().GetByNameAsync("Default"))!.ConnectionString.Should().Be(OwnConn);
        _secrets.Secrets.Values.Where(s => s.Value == OwnConn).Should().ContainSingle().Which.TenantId.Should().Be(ProjectTenant);
    }

    [Fact]
    public async Task ACallerCannotSetThePlatformMarkThroughASave()
    {
        await Store().SaveAsync(new StorageSettings { Name = "Default", StorageStrategy = "Azure", IsPlatformManaged = true }, secrets: null);

        (await Store().GetSettingsAsync("Default"))!.IsPlatformManaged.Should().BeFalse();
    }
}
