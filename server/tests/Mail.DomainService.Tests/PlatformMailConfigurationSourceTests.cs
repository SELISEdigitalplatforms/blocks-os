using Blocks.Genesis;
using Blocks.TestSupport;
using FluentAssertions;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Moq;

namespace Mail.DomainService.Tests
{
    /// <summary>
    /// The platform record: a project's credential-less copy is replaced at send time by the root tenant's record, read
    /// from the root database (real Mongo here) and sent with the root tenant's credential.
    /// </summary>
    public sealed class PlatformMailConfigurationSourceTests : IDisposable
    {
        private const string RootTenant = "root-tenant";
        private const string ProjectTenant = "project-tenant";
        private const string RootDbName = "root-db";

        private readonly MongoClient _client = new(MongoIntegrationFixture.ConnectionString);
        private readonly string _dbName = "pmail_" + Guid.NewGuid().ToString("N")[..12];
        private readonly RecordingLogger<PlatformMailConfigurationSource> _logger = new();

        private IMongoDatabase RootDb => _client.GetDatabase(_dbName);

        public void Dispose()
        {
            _client.DropDatabase(_dbName);
            _client.Dispose();
            BlocksContext.ClearContext();
        }

        private PlatformMailConfigurationSource Source(string? rootTenantId = RootTenant)
        {
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetDatabase("main", RootDbName, It.IsAny<bool>())).Returns(RootDb);
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns("main");
            secret.SetupGet(s => s.RootDatabaseName).Returns(RootDbName);
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [PlatformMailConfigurationSource.RootTenantIdKey] = rootTenantId })
                .Build();
            return new PlatformMailConfigurationSource(provider.Object, secret.Object, configuration, _logger);
        }

        private Task RootRecordsAsync(params MailServerConfiguration[] records) =>
            RootDb.GetCollection<MailServerConfiguration>(PlatformMailConfigurationSource.CollectionName).InsertManyAsync(records);

        private static MailServerConfiguration RootRecord(string id, string host = "root-smtp.example.com") => new()
        {
            ItemId = id, Name = "Default", IsDefault = true, Host = host, Port = 587, SenderName = "Blocks",
            SenderAddress = "platform@example.com", SenderUserName = "root-user", AccountPasswordReference = "root-ref",
            OrganizationId = "default",
        };

        /// <summary>What project setup now copies: safe fields only.</summary>
        private static MailServerConfiguration ProjectCopy(string id = "cfg-1", string? senderName = "Project sender") => new()
        {
            ItemId = id, Name = "Default", IsDefault = true, SenderName = senderName!, SenderAddress = "platform@example.com",
            OrganizationId = "default",
        };

        private static BlocksTestContext As(string tenantId) => new(tenantId: tenantId);

        [Fact]
        public async Task ProjectCopy_IsReplacedByTheRootRecord_WithTheProjectsSenderName_AndTheRootTenantForTheCredential()
        {
            await RootRecordsAsync(RootRecord("cfg-1"));

            using var _ = As(ProjectTenant);
            var effective = await Source().ResolveAsync(ProjectCopy());

            effective.CredentialTenantId.Should().Be(RootTenant);
            effective.Configuration.ItemId.Should().Be("cfg-1");
            effective.Configuration.Host.Should().Be("root-smtp.example.com");
            effective.Configuration.SenderUserName.Should().Be("root-user");
            effective.Configuration.AccountPasswordReference.Should().Be("root-ref");
            effective.Configuration.SenderAddress.Should().Be("platform@example.com");
            effective.Configuration.SenderName.Should().Be("Project sender");
        }

        [Fact]
        public async Task ProjectCopyWithoutASenderName_KeepsTheRootSenderName()
        {
            await RootRecordsAsync(RootRecord("cfg-1"));

            using var _ = As(ProjectTenant);
            var effective = await Source().ResolveAsync(ProjectCopy(senderName: null));

            effective.Configuration.SenderName.Should().Be("Blocks");
        }

        [Fact]
        public async Task AHostOnTheProjectCopy_IsNeverUsed()
        {
            await RootRecordsAsync(RootRecord("cfg-1"));
            var copy = ProjectCopy();
            copy.Host = "attacker.example";
            copy.SenderUserName = "attacker";

            using var _ = As(ProjectTenant);
            var effective = await Source().ResolveAsync(copy);

            effective.Configuration.Host.Should().Be("root-smtp.example.com");
            effective.Configuration.SenderUserName.Should().Be("root-user");
        }

        [Fact]
        public async Task TheRootRecordWithTheSameId_IsPreferred()
        {
            await RootRecordsAsync(RootRecord("aaa", host: "other.example.com"), RootRecord("cfg-1"));

            using var _ = As(ProjectTenant);
            var effective = await Source().ResolveAsync(ProjectCopy("cfg-1"));

            effective.Configuration.Host.Should().Be("root-smtp.example.com");
        }

        [Fact]
        public async Task NoRootRecordWithTheSameId_TheRootsPlatformRecordIsUsed()
        {
            await RootRecordsAsync(RootRecord("root-only"));

            using var _ = As(ProjectTenant);
            var effective = await Source().ResolveAsync(ProjectCopy("cfg-1"));

            effective.CredentialTenantId.Should().Be(RootTenant);
            effective.Configuration.ItemId.Should().Be("cfg-1");
            effective.Configuration.Host.Should().Be("root-smtp.example.com");
        }

        [Theory]
        [InlineData("own-ref", null, null)]
        [InlineData(null, "legacy-plaintext", null)]
        [InlineData(null, null, "own-client-secret-ref")]
        public async Task ARecordWithItsOwnCredential_IsUsedAsItIs(string? passwordReference, string? password, string? clientSecretReference)
        {
            await RootRecordsAsync(RootRecord("cfg-1"));
            var own = ProjectCopy();
            own.Host = "own-smtp.example.com";
            own.AccountPasswordReference = passwordReference;
            own.AccountPassword = password!;
            own.ClientSecretReference = clientSecretReference;

            using var _ = As(ProjectTenant);
            var effective = await Source().ResolveAsync(own);

            effective.Configuration.Should().BeSameAs(own);
            effective.CredentialTenantId.Should().BeNull();
        }

        [Fact]
        public async Task ANonPlatformRecord_IsUsedAsItIs()
        {
            await RootRecordsAsync(RootRecord("cfg-1"));
            var own = ProjectCopy();
            own.IsDefault = false;

            using var _ = As(ProjectTenant);
            var effective = await Source().ResolveAsync(own);

            effective.Configuration.Should().BeSameAs(own);
            effective.CredentialTenantId.Should().BeNull();
        }

        [Fact]
        public async Task TheRootTenant_UsesItsOwnRecord()
        {
            await RootRecordsAsync(RootRecord("cfg-1"));
            var copy = ProjectCopy();

            using var _ = As(RootTenant);
            var effective = await Source().ResolveAsync(copy);

            effective.Configuration.Should().BeSameAs(copy);
            effective.CredentialTenantId.Should().BeNull();
        }

        [Fact]
        public async Task NoRootTenantConfigured_TheCopyIsUsedAsItIs_AndAnErrorIsLogged()
        {
            await RootRecordsAsync(RootRecord("cfg-1"));
            var copy = ProjectCopy();

            using var _ = As(ProjectTenant);
            var effective = await Source(rootTenantId: null).ResolveAsync(copy);

            effective.Configuration.Should().BeSameAs(copy);
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("RootTenantIdNotConfigured"));
        }

        [Fact]
        public async Task NoRootPlatformRecord_TheCopyIsUsedAsItIs_AndAnErrorIsLogged()
        {
            var copy = ProjectCopy();

            using var _ = As(ProjectTenant);
            var effective = await Source().ResolveAsync(copy);

            effective.Configuration.Should().BeSameAs(copy);
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("NoRootPlatformRecord"));
        }

        [Fact]
        public async Task AnInboundRootRecord_IsNeverUsed()
        {
            var inbound = RootRecord("cfg-1");
            inbound.IsInbound = true;
            await RootRecordsAsync(inbound);

            using var _ = As(ProjectTenant);
            var copy = ProjectCopy();
            var effective = await Source().ResolveAsync(copy);

            effective.Configuration.Should().BeSameAs(copy);
        }

        [Fact]
        public async Task TheLogLines_CarryIdsOnly()
        {
            await RootRecordsAsync(RootRecord("cfg-1"));

            using var _ = As(ProjectTenant);
            await Source().ResolveAsync(ProjectCopy());

            _logger.Entries.Should().OnlyContain(e => !e.Message.Contains("root-smtp") && !e.Message.Contains("root-user") && !e.Message.Contains("root-ref"));
        }
    }
}
