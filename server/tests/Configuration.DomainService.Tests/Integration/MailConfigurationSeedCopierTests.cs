using System;
using System.Linq;
using System.Threading.Tasks;
using Identifier.DomainService.Projects;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Blocks.TestSupport;

namespace Configuration.DomainService.Tests.Integration
{
    /// <summary>
    /// New project: seed mail configurations copied with their safe fields only. The platform account's transport and
    /// credential stay in the root tenant (read at send time), so no secret is read or written here. Seed and project
    /// docs in real Mongo.
    /// </summary>
    [Collection(MongoIntegrationCollection.Name)]
    public class MailConfigurationSeedCopierTests
    {
        private const string ProjectTenant = "project-tenant";
        private const string Creator = "creator";
        private const string SeedPassword = "seed-mailbox-pw";
        private const string SeedReference = "root-ref-7f3a";

        /// <summary>Transport and credential fields of a mail configuration: none may reach a project.</summary>
        private static readonly string[] TransportAndCredentialFields =
        {
            "Host", "Port", "EnableSSL", "SenderUserName", "AccountPassword", "AccountPasswordReference",
            "ClientSecretReference", "TenantId", "ClientId", "MailboxAddress", "UseDefaultCredentials",
            "SmtpClient", "IsEnableSnsConfiguration",
        };

        private readonly MongoIntegrationFixture _fixture;
        private readonly RecordingLogger<MailConfigurationSeedCopier> _logger = new();
        private readonly string _tag = Guid.NewGuid().ToString("N")[..8];

        public MailConfigurationSeedCopierTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        private IMongoDatabase SeedDb => _fixture.DbContextProvider.GetDatabase("", "mseed-" + _tag);

        private IMongoDatabase ProjectDb => _fixture.DbContextProvider.GetDatabase("", "mproj-" + _tag);

        private IMongoCollection<BsonDocument> ProjectConfigs => ProjectDb.GetCollection<BsonDocument>(MailConfigurationSeedCopier.CollectionName);

        private Task CopyAsync() => new MailConfigurationSeedCopier(_logger).CopyAsync(SeedDb, ProjectDb, ProjectTenant, Creator);

        private Task SeedAsync(params BsonDocument[] configurations) =>
            SeedDb.GetCollection<BsonDocument>(MailConfigurationSeedCopier.CollectionName).InsertManyAsync(configurations);

        private Task<BsonDocument> ProjectConfigAsync(string id) => ProjectConfigs.Find(new BsonDocument("_id", id)).SingleAsync();

        /// <summary>A seed record with every transport and credential field set, password and OAuth alike.</summary>
        private static BsonDocument PlatformRecord(string id) => new()
        {
            { "_id", id }, { "Name", "Default" }, { "Host", "email-smtp.eu-west-1.amazonaws.com" }, { "Port", 587 },
            { "EnableSSL", true }, { "SenderName", "Blocks" }, { "SenderAddress", "noreply@example.test" },
            { "SenderUserName", "smtp-user" }, { "AccountPassword", SeedPassword }, { "AccountPasswordReference", SeedReference },
            { "ClientSecretReference", "root-client-secret-ref" }, { "TenantId", "entra-tenant" }, { "ClientId", "entra-client" },
            { "MailboxAddress", "mailbox@example.test" }, { "UseDefaultCredentials", false }, { "SmtpClient", 1 },
            { "IsEnableSnsConfiguration", true }, { "AuthenticationType", 0 }, { "SecurityMode", 0 },
            { "IsDefault", true }, { "IsInbound", false }, { "Provider", 1 }, { "OrganizationId", "default" },
            { "CreatedBy", "seed-admin" }, { "LastUpdatedBy", "seed-admin" },
        };

        // ---------- what a project gets ----------

        [Fact]
        public async Task PlatformRecord_IsCopiedWithItsSafeFieldsOnly_NoTransportOrCredential()
        {
            await SeedAsync(PlatformRecord("cfg-1"));

            await CopyAsync();

            var copy = await ProjectConfigAsync("cfg-1");
            copy.Names.Should().BeSubsetOf(MailConfigurationSeedCopier.CopiedFields.Append("CreatedBy").Append("LastUpdatedBy"));
            foreach (var field in TransportAndCredentialFields)
                copy.Contains(field).Should().BeFalse(field);
            copy.ToJson().Should().NotContain(SeedPassword).And.NotContain(SeedReference).And.NotContain("email-smtp");
        }

        [Fact]
        public async Task Copy_KeepsTheSeedsIdSenderAndFlags_AndIsOwnedByTheCreator()
        {
            await SeedAsync(PlatformRecord("cfg-1"));

            await CopyAsync();

            var copy = await ProjectConfigAsync("cfg-1");
            copy["Name"].AsString.Should().Be("Default");
            copy["SenderName"].AsString.Should().Be("Blocks");
            copy["SenderAddress"].AsString.Should().Be("noreply@example.test");
            copy["IsDefault"].AsBoolean.Should().BeTrue();
            copy["IsInbound"].AsBoolean.Should().BeFalse();
            copy["Provider"].AsInt32.Should().Be(1);
            copy["CreatedBy"].AsString.Should().Be(Creator);
            copy["LastUpdatedBy"].AsString.Should().Be(Creator);
        }

        [Fact]
        public async Task AFieldNotOnTheAllowList_IsNotCopied()
        {
            var seed = PlatformRecord("cfg-1");
            seed["SomeFutureTransportField"] = "value";
            await SeedAsync(seed);

            await CopyAsync();

            (await ProjectConfigAsync("cfg-1")).Contains("SomeFutureTransportField").Should().BeFalse();
        }

        // ---------- retries ----------

        [Fact]
        public async Task ConfigurationTheProjectHas_IsLeftAlone_AndARetryCopiesNothingTwice()
        {
            await SeedAsync(PlatformRecord("cfg-1"), PlatformRecord("cfg-2"));
            await ProjectConfigs.InsertOneAsync(new BsonDocument { { "_id", "cfg-1" }, { "Name", "changed by the project" } });

            await CopyAsync();
            await CopyAsync();

            (await ProjectConfigAsync("cfg-1"))["Name"].AsString.Should().Be("changed by the project");
            (await ProjectConfigs.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(2);
        }

        [Fact]
        public async Task EmptySeed_CopiesNothing()
        {
            await CopyAsync();

            (await ProjectConfigs.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
        }

        [Fact]
        public async Task TheLogLine_NamesIdsOnly()
        {
            await SeedAsync(PlatformRecord("cfg-1"));

            await CopyAsync();

            _logger.Entries.Should().ContainSingle(e => e.Message.Contains("copied=cfg-1"));
            _logger.Entries.Should().OnlyContain(e => !e.Message.Contains(SeedPassword) && !e.Message.Contains(SeedReference) && !e.Message.Contains("email-smtp"));
        }
    }
}
