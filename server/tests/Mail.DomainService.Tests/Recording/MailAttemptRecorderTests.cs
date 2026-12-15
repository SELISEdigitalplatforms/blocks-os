using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails;
using Mail.DomainService.Mails.Recording;
using Mail.DomainService.Shared.Enums;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using EmailTemplate = Blocks.Genesis.Entities.Os.EmailTemplate;

namespace Mail.DomainService.Tests.Recording
{
    /// <summary>
    /// Story #373 Phase 2 §6.2: the attempt row, on a real MongoDB (EphemeralMongo). One row per attempt, metadata
    /// only, in the tenant database of the send's context, written without the data access policy and never failing
    /// the send.
    /// </summary>
    public sealed class MailAttemptRecorderTests : IDisposable
    {
        private static readonly DateTime Now = new(2026, 12, 14, 10, 0, 1, DateTimeKind.Utc);

        private readonly MailAttemptMongo _mongo = new();
        private readonly Mock<IMailAttemptIndex> _index = new();
        private readonly LevelLogger<MailAttemptRecorder> _log = new();

        public void Dispose() => _mongo.Dispose();

        private MailAttemptRecorder Recorder(IDbContextProvider? provider = null)
        {
            var time = new Blocks.TestSupport.ManualTimeProvider(new DateTimeOffset(Now));
            return new MailAttemptRecorder(provider ?? _mongo.Provider, _index.Object, _log, time);
        }

        private static IDisposable InTenant(string? tenantId)
        {
            var previous = BlocksContext.GetContext();
            BlocksContext.SetContext(
                BlocksContext.Create(tenantId, [], "user", true, "", "", DateTime.MaxValue, "", [], "", "", "", "", "", tenantId),
                true);
            return new RestoreContext(previous);
        }

        private sealed class RestoreContext(BlocksContext? previous) : IDisposable
        {
            public void Dispose() => BlocksContext.SetContext(previous!, previous is not null);
        }

        internal static MailToBeSent AMail(string id, bool test = false) => new()
        {
            ItemId = id,
            CorrelationId = "corr-1",
            Name = "welcome",
            Language = "en-US",
            To = ["a@x.com", "b@y.com"],
            Cc = ["cc@x.com"],
            Bcc = ["hidden@x.com"],
            Attachments = ["file-1"],
            IsTestMail = test,
            BodyDataContext = new Dictionary<string, string> { ["Code"] = "123456" },
            SubjectDataContext = new Dictionary<string, string> { ["Name"] = "Ann" },
            EmailTemplate = new EmailTemplate { Name = "welcome", TemplateSubject = "Hello {{Name}}", TemplateBody = "<p>Your code {{Code}}</p>" },
            MailServerConfiguration = new MailServerConfiguration
            {
                ItemId = "cfg-1",
                Provider = MailServiceProvider.Office365Smtp,
                SenderAddress = "no-reply@x.com",
                SenderName = "Shop",
            }
        };

        private BsonDocument Stored(string tenant, string id) =>
            _mongo.Raw(tenant).Find(new BsonDocument("_id", id)).Single();

        private List<string> NotRecorded() =>
            _log.Entries.Where(e => e.Level == LogLevel.Warning && e.Message.StartsWith("MAIL ATTEMPT NOT RECORDED", StringComparison.Ordinal))
                .Select(e => e.Full).ToList();

        [Fact]
        public async Task A_sent_attempt_is_one_metadata_only_row()
        {
            // H1, H2, C3: the fields of §6.2 and nothing of the body, MIME, data contexts, attachments, Cc or Bcc.
            var tenant = MailAttemptMongo.NewTenantId();
            var id = Guid.NewGuid().ToString();
            using (InTenant(tenant))
            {
                await Recorder().RecordAsync(AMail(id), null, null);
            }

            var row = Stored(tenant, id);
            row.Names.Should().BeEquivalentTo(
                "_id", "MessageId", "MailId", "MailServerConfigurationId", "Subject", "From", "To", "Status", "Error",
                "Date", "IsInbound", "Purpose", "Language", "Provider", "CorrelationId", "IsTestMail", "Body", "RawMime");
            row["_id"].AsString.Should().Be(id);
            row["MessageId"].AsString.Should().Be(id);
            row["MailId"].AsString.Should().Be(id);
            row["Status"].AsString.Should().Be("Sent");
            row["Date"].ToUniversalTime().Should().Be(Now);
            row["From"].AsString.Should().Be("no-reply@x.com");
            row["To"].AsString.Should().Be("a@x.com, b@y.com");
            row["Subject"].AsString.Should().Be("Hello Ann");
            row["MailServerConfigurationId"].AsString.Should().Be("cfg-1");
            row["Purpose"].AsString.Should().Be("welcome");
            row["Language"].AsString.Should().Be("en-US");
            row["Provider"].AsString.Should().Be("Office365Smtp");
            row["CorrelationId"].AsString.Should().Be("corr-1");
            row["IsTestMail"].Should().Be(BsonBoolean.False, "an attempt row always says whether it was a test mail");
            row["IsInbound"].AsBoolean.Should().BeFalse();
            row["Error"].Should().Be(BsonNull.Value);
            row["Body"].Should().Be(BsonNull.Value);
            row["RawMime"].Should().Be(BsonNull.Value);
            row.ToJson().Should().NotContain("123456").And.NotContain("hidden@x.com").And.NotContain("cc@x.com").And.NotContain("file-1");
            NotRecorded().Should().BeEmpty();
        }

        [Fact]
        public async Task A_failed_test_mail_is_a_Failed_row_with_its_code_and_error()
        {
            // H2, H5; C12: the status is stored, and read back, as the string "Failed".
            var tenant = MailAttemptMongo.NewTenantId();
            var id = Guid.NewGuid().ToString();
            using (InTenant(tenant))
            {
                await Recorder().RecordAsync(AMail(id, test: true), "The mail was not sent (O365_TOKEN_ACQUISITION_FAILED).", "O365_TOKEN_ACQUISITION_FAILED");
            }

            var row = Stored(tenant, id);
            row["Status"].AsString.Should().Be("Failed");
            row["FailureCode"].AsString.Should().Be("O365_TOKEN_ACQUISITION_FAILED");
            row["Error"].AsString.Should().Be("The mail was not sent (O365_TOKEN_ACQUISITION_FAILED).");
            row["IsTestMail"].AsBoolean.Should().BeTrue();

            var typed = await _mongo.Tenant(tenant).GetCollection<MailBoxEntity>("MailBoxEntitys").Find(m => m.ItemId == id).SingleAsync();
            typed.Status.Should().Be(MailStatus.Failed);
        }

        [Fact]
        public async Task A_mail_without_its_template_or_configuration_leaves_those_fields_empty()
        {
            // §6.2: subject, sender, configuration and provider are null when the mapping is incomplete.
            var tenant = MailAttemptMongo.NewTenantId();
            var id = Guid.NewGuid().ToString();
            var mail = AMail(id);
            mail.EmailTemplate = null!;
            mail.MailServerConfiguration = null!;
            mail.To = null!;
            using (InTenant(tenant))
            {
                await Recorder().RecordAsync(mail, "The mail is missing its template or server configuration.", MailFailureCode.MappingIncomplete);
            }

            var row = Stored(tenant, id);
            row["Subject"].Should().Be(BsonNull.Value);
            row["From"].Should().Be(BsonNull.Value);
            row["MailServerConfigurationId"].Should().Be(BsonNull.Value);
            row.Contains("Provider").Should().BeFalse();
            row["To"].AsString.Should().BeEmpty();
            row["FailureCode"].AsString.Should().Be(MailFailureCode.MappingIncomplete);
        }

        [Fact]
        public async Task The_row_goes_to_the_tenant_of_the_context_only()
        {
            // C8
            var tenantA = MailAttemptMongo.NewTenantId();
            var tenantB = MailAttemptMongo.NewTenantId();
            var id = Guid.NewGuid().ToString();
            using (InTenant(tenantA))
            {
                await Recorder().RecordAsync(AMail(id), null, null);
            }

            (await _mongo.Raw(tenantA).CountDocumentsAsync(new BsonDocument("MailId", id))).Should().Be(1);
            (await _mongo.Raw(tenantB).CountDocumentsAsync(new BsonDocument("MailId", id))).Should().Be(0);
            _index.Verify(i => i.EnsureInBackground(tenantA), Times.Once);
            _index.Verify(i => i.EnsureInBackground(tenantB), Times.Never);
        }

        [Fact]
        public async Task Without_a_tenant_nothing_is_written_and_one_warning_says_so()
        {
            // C1
            var provider = new Mock<IDbContextProvider>(MockBehavior.Strict);
            using (InTenant(null))
            {
                await Recorder(provider.Object).RecordAsync(AMail("mail-1"), null, null);
            }

            NotRecorded().Should().ContainSingle().Which.Should().Contain("itemId=mail-1").And.Contain("exceptionType=none");
            _index.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task A_second_row_for_one_mail_id_is_logged_and_never_thrown()
        {
            // C13: duplicate key.
            var tenant = MailAttemptMongo.NewTenantId();
            var id = Guid.NewGuid().ToString();
            using (InTenant(tenant))
            {
                await Recorder().RecordAsync(AMail(id), null, null);
                var again = () => Recorder().RecordAsync(AMail(id), "x", MailFailureCode.SendFailed);
                await again.Should().NotThrowAsync();
            }

            (await _mongo.Raw(tenant).CountDocumentsAsync(new BsonDocument("_id", id))).Should().Be(1);
            var warning = NotRecorded().Should().ContainSingle().Subject;
            warning.Should().Contain($"itemId={id}").And.Contain("exceptionType=MongoWriteException");
        }

        [Fact]
        public async Task A_database_that_throws_is_logged_with_the_exception_and_never_thrown()
        {
            // C1, P4: no retry, no other call.
            var collection = new Mock<IMongoCollection<MailBoxEntity>>();
            collection.Setup(c => c.InsertOneAsync(It.IsAny<MailBoxEntity>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("server selection timed out"));
            var database = new Mock<IMongoDatabase>();
            database.Setup(d => d.GetCollection<MailBoxEntity>("MailBoxEntitys", It.IsAny<MongoCollectionSettings>())).Returns(collection.Object);
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetDatabase("tenant-a")).Returns(database.Object);

            using (InTenant("tenant-a"))
            {
                var record = () => Recorder(provider.Object).RecordAsync(AMail("mail-1"), null, null);
                await record.Should().NotThrowAsync();
            }

            NotRecorded().Should().ContainSingle().Which.Should().Contain("exceptionType=TimeoutException").And.Contain("server selection timed out");
            collection.Verify(c => c.InsertOneAsync(It.IsAny<MailBoxEntity>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task A_tenant_without_a_database_is_logged_and_never_thrown()
        {
            var provider = new Mock<IDbContextProvider>();
            using (InTenant("tenant-a"))
            {
                await Recorder(provider.Object).RecordAsync(AMail("mail-1"), null, null);
            }

            NotRecorded().Should().ContainSingle().Which.Should().Contain("exceptionType=InvalidOperationException");
        }

        [Fact]
        public async Task A_mail_is_required()
        {
            var record = () => Recorder().RecordAsync(null!, null, null);

            await record.Should().ThrowAsync<ArgumentNullException>();
        }

        [Fact]
        public void The_recorder_writes_outside_the_data_access_policy()
        {
            // C2, D15: a system audit row; nothing in the recorder can ask the policy.
            typeof(MailAttemptRecorder).GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType)
                .Should().NotContain(typeof(Blocks.DataAccess.IBlocksDataAccess));
        }
    }
}
