using Blocks.Genesis;
using Blocks.TestSupport;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using Data.Worker.Jobs;

namespace Workers.Tests.DataHost;

/// <summary>
/// The DSC and storage-config migrations read tenant rows straight from the root DB, so the stored connection string
/// may be encrypted (enc:v1:...). TenantDb must open the tenant DB with the plain string.
/// </summary>
public class DscMigrationDatabasesTests
{
    private const string TenantId = "T1";
    private const string PlainConnection = "mongodb://tenant-host/";
    private const string TenantDbName = "tenant_db";

    private static (DscMigrationDatabases Databases, Mock<IDbContextProvider> Provider) Build()
    {
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
            .Returns(Mock.Of<IMongoDatabase>());
        var secret = new BlocksSecret { DatabaseConnectionString = "mongodb://root/", RootDatabaseName = "root" };
        return (new DscMigrationDatabases(provider.Object, secret, TestTenantDbKeys.Protector()), provider);
    }

    [Fact]
    public void TenantDb_EncryptedStoredValue_OpensWithPlainConnection()
    {
        var (databases, provider) = Build();
        var tenant = new DscTenant(TenantId, false, false, TestTenantDbKeys.Encrypt(TenantId, PlainConnection), TenantDbName);

        databases.TenantDb(tenant);

        provider.Verify(p => p.GetDatabase(PlainConnection, TenantDbName, false), Times.Once);
    }

    [Fact]
    public void TenantDb_PlainStoredValue_PassesThrough()
    {
        var (databases, provider) = Build();

        databases.TenantDb(new DscTenant(TenantId, false, false, PlainConnection, TenantDbName));

        provider.Verify(p => p.GetDatabase(PlainConnection, TenantDbName, false), Times.Once);
    }

    [Fact]
    public void TenantDb_ValueOfAnotherTenant_FailsWithoutOpening()
    {
        var (databases, provider) = Build();
        var copied = new DscTenant(TenantId, false, false, TestTenantDbKeys.Encrypt("OTHER", PlainConnection), TenantDbName);

        FluentActions.Invoking(() => databases.TenantDb(copied))
            .Should().Throw<TenantDbConnectionProtectionException>()
            .Which.Message.Should().NotContain(PlainConnection);
        provider.Verify(p => p.GetDatabase(It.IsAny<string>(), TenantDbName, It.IsAny<bool>()), Times.Never);
    }
}
