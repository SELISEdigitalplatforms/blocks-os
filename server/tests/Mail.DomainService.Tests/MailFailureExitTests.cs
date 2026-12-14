using Blocks.Genesis;
using Blocks.Notifications;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Mail.DomainService.Dtos;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails;
using Mail.DomainService.Mails.Office365;
using Mail.DomainService.Mails.Recording;
using Mail.DomainService.Mails.Strategies;
using Mail.DomainService.Services;
using Mail.DomainService.Shared.Enums;
using Mail.DomainService.Tests.Recording;
using Blocks.Genesis.Entities.Logic;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using EmailTemplate = Blocks.Genesis.Entities.Os.EmailTemplate;

namespace Mail.DomainService.Tests
{
    /// <summary>
    /// #377 §6.4: every exit of the send pipeline, through the real orchestrator and, where it
    /// matters, the real provider senders. Each test checks the three places a failure surfaces:
    /// the HTTP response (<c>Send</c> and <c>Code</c>), the status event (<c>Error</c> and
    /// <c>FailureCode</c>) and the admin notification (<c>Ids.failureCode</c>).
    /// </summary>
    public class MailFailureExitTests
    {
        private const string MailId = "mail-1";
        private const string TenantId = "tenant-a";
        private const string Reference = "s-123";
        private const string SmtpText = "The SMTP server did not accept the message.";

        private readonly Mock<IMessageClient> _messages = new();
        private readonly Mock<IBuiltInNotificationSender> _builtIn = new();
        private readonly Mock<IMailAttachmentResolver> _attachments = new();
        private readonly CapturingLogger<SendMailService> _log = new();
        private readonly MailStatusEventOptions _statusOptions = new();
        private readonly List<BuiltInNotificationPayload> _notified = [];
        private readonly CapturingAttemptRecorder _attempts = new();
        private IMailAttemptRecorder? _recorder;
        private readonly ManualTimeProvider _time = new();
        private readonly LevelLogger<MailKitSmtpClient> _mailKitLog = new();
        private readonly LevelLogger<Office365SmtpClient> _o365Log = new();
        private Mock<Blocks.Secrets.ISecretService>? _secrets;
        private Action<int, ScriptedSmtpSession>? _script;
        private Exception? _netFailure;

        public MailFailureExitTests()
        {
            _attachments
                .Setup(a => a.ResolveAsync(It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            _builtIn
                .Setup(b => b.SendToTenantAdminsAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<BuiltInNotificationPayload>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Callback((string _, string _, BuiltInNotificationPayload p, string? _, CancellationToken _) => _notified.Add(p))
                .ReturnsAsync(true);
        }

        // ------------------------------------------------------------------ harness

        private ScriptedMailKitSmtpClient? _mailKit;
        private ScriptedOffice365SmtpClient? _o365Smtp;
        private ThrowingNetSmtpClient? _net;

        /// <summary>Every provider as in production, on scripted transports; or only the senders given.</summary>
        private SendMailService Service(params IOutboundMailSender[] senders)
        {
            _mailKit = new ScriptedMailKitSmtpClient(_mailKitLog, new ConfigurationBuilder().Build(), _time, _script);
            _o365Smtp = new ScriptedOffice365SmtpClient(_o365Log, _time, _script);
            _net = new ThrowingNetSmtpClient(() => _netFailure);

            var services = new ServiceCollection();
            services.AddSingleton<MailKitSmtpClient>(_mailKit);
            services.AddSingleton<MicrosoftSmtpClient>(_net);
            var provider = new SmtpClientProvider(services.BuildServiceProvider(), NullLogger<SmtpClientProvider>.Instance);

            var registry = new OutboundMailSenderRegistry(senders.Length > 0
                ? senders
                :
                [
                    new AmazonSesMailSender(provider),
                    new ZohoMailSender(provider),
                    new GmailMailSender(provider),
                    new Office365MailSender(Graph(new InvalidOperationException("not used")).Object, _o365Smtp, NullLogger<Office365MailSender>.Instance)
                ]);

            return new SendMailService(
                _log,
                Mock.Of<IMailRepository>(),
                registry,
                new MailSendResolvers(_attachments.Object, MailSecretsTestDoubles.PasswordResolver(_secrets)),
                _messages.Object,
                Options.Create(_statusOptions),
                _builtIn.Object,
                _recorder ?? _attempts);
        }

        /// <summary>The real Graph sender whose token request fails with <paramref name="tokenFailure"/>.</summary>
        private static Mock<Office365GraphMailSender> Graph(Exception tokenFailure)
        {
            var tokens = new Mock<IOffice365TokenProvider>();
            tokens.Setup(t => t.GetTokenAsync(It.IsAny<Office365TokenRequest>(), It.IsAny<CancellationToken>())).ThrowsAsync(tokenFailure);
            return new Mock<Office365GraphMailSender>(tokens.Object, Mock.Of<IHttpClientFactory>(), NullLogger<Office365GraphMailSender>.Instance)
            {
                CallBase = true
            };
        }

        private static Mock<IOutboundMailSender> Sender(MailServiceProvider provider = MailServiceProvider.Zoho)
        {
            var sender = new Mock<IOutboundMailSender>();
            sender.SetupGet(s => s.Provider).Returns(provider);
            return sender;
        }

        /// <summary>The HTTP path: the real <see cref="MailService"/> over <paramref name="sendService"/>, validation passing.</summary>
        private static Task<BaseMutationResponse> Respond(SendMailService sendService, MailToBeSent mail, ValidationResult? validation = null)
        {
            var validator = new Mock<IValidator<MailToBeSent>>();
            validator.Setup(v => v.ValidateAsync(It.IsAny<MailToBeSent>(), It.IsAny<CancellationToken>())).ReturnsAsync(validation ?? new ValidationResult());

            return new MailService(validator.Object, Mock.Of<IMessageClient>(), Mock.Of<IMailRepository>(), sendService, NullLogger<MailService>.Instance)
                .ProcessMailSent(mail);
        }

        private static MailToBeSent AMail(MailServiceProvider provider = MailServiceProvider.Zoho, bool test = false)
        {
            var mail = new MailToBeSent
            {
                ItemId = MailId,
                CorrelationId = "corr-1",
                Name = "welcome",
                Language = "en-US",
                To = ["someone@example.com"],
                Attachments = [],
                IsTestMail = test,
                BodyDataContext = new Dictionary<string, string>(),
                SubjectDataContext = new Dictionary<string, string>(),
                EmailTemplate = new EmailTemplate { Name = "welcome", TemplateSubject = "Hello", TemplateBody = "<p>Hello</p>" },
                MailServerConfiguration = new MailServerConfiguration
                {
                    ItemId = "cfg-1",
                    Provider = provider,
                    Host = "smtp.example.com",
                    Port = 587,
                    SenderName = "Blocks",
                    SenderAddress = "no-reply@example.com",
                    SenderUserName = "user",
                    AccountPassword = "pass",
                    IsEnableSnsConfiguration = false
                }
            };

            if (provider == MailServiceProvider.Office365Smtp)
            {
                var config = mail.MailServerConfiguration;
                config.Host = "smtp.office365.com";
                config.SecurityMode = MailSecurityMode.StartTls;
                config.SenderUserName = "support@contoso.com";
            }

            return mail;
        }

        private static MailToBeSent AGraphMail()
        {
            var mail = AMail(MailServiceProvider.Office365Smtp);
            var config = mail.MailServerConfiguration;
            config.AuthenticationType = MailAuthenticationType.OAuthClientCredentials;
            config.TenantId = "contoso-tenant";
            config.ClientId = "mailer-app";
            config.ClientSecretReference = "secret-1";
            config.MailboxAddress = "mailer@contoso.com";
            config.SenderUserName = null!;
            config.AccountPassword = null!;
            return mail;
        }

        private List<MailSentEvent> Events => _messages.Invocations
            .Select(i => i.Arguments.FirstOrDefault())
            .OfType<ConsumerMessage<MailSentEvent>>()
            .Select(m => m.Payload)
            .ToList();

        private static IDisposable InTenant()
        {
            var previous = BlocksContext.GetContext();
            BlocksContext.SetContext(
                BlocksContext.Create(TenantId, [], "user", true, "", "", DateTime.MaxValue, "", [], "", "", "", "", "", TenantId),
                true);
            return new RestoreContext(previous);
        }

        private sealed class RestoreContext(BlocksContext? previous) : IDisposable
        {
            public void Dispose() => BlocksContext.SetContext(previous!, previous is not null);
        }

        /// <summary>H1, H7, H8, H9: response, one event, one notification and one attempt row all carry <paramref name="code"/>.</summary>
        private void AssertFailure(BaseMutationResponse response, string code, string eventError)
        {
            AssertFailureReported(response, code, eventError);
            AssertAttempt(MailStatus.Failed, code, eventError);
        }

        private void AssertFailureReported(BaseMutationResponse response, string code, string eventError)
        {
            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().Equal(new Dictionary<string, string>
            {
                ["Send"] = $"The mail was not sent ({code}). Mail id: {MailId}",
                ["Code"] = code
            });

            var published = Events.Should().ContainSingle().Subject;
            published.IsSuccess.Should().BeFalse();
            published.FailureCode.Should().Be(code);
            published.Error.Should().Be(eventError);

            var notice = _notified.Should().ContainSingle().Subject;
            notice.Ids.Should().Equal(new Dictionary<string, string?>
            {
                ["mailId"] = MailId,
                ["purpose"] = "welcome",
                ["language"] = "en-US",
                ["failureCode"] = code
            });
        }

        /// <summary>
        /// Story #373 Phase 2 H1, H2, C3: exactly one attempt row, whose code and error are the response's code and
        /// the event's error, with the mail's metadata and no body or MIME.
        /// </summary>
        private MailBoxEntity AssertAttempt(MailStatus status, string? code, string? error)
        {
            var row = _attempts.Rows.Should().ContainSingle("one row per send attempt").Subject;
            row.ItemId.Should().Be(MailId);
            row.MessageId.Should().Be(MailId);
            row.MailId.Should().Be(MailId);
            row.Status.Should().Be(status);
            row.FailureCode.Should().Be(code);
            row.Error.Should().Be(error);
            row.Purpose.Should().Be("welcome");
            row.Language.Should().Be("en-US");
            row.CorrelationId.Should().Be("corr-1");
            row.IsInbound.Should().BeFalse();
            row.Body.Should().BeNull();
            row.RawMime.Should().BeNull();
            return row;
        }

        private static string NewText(string code) => $"The mail was not sent ({code}).";

        // ------------------------------------------------------------------ E2 to E13

        [Fact]
        public async Task E2_MissingTemplateOrConfiguration_IsMappingIncomplete_WithTheUnchangedEventText()
        {
            using var _ = InTenant();
            var mail = AMail();
            mail.EmailTemplate = null!;

            var result = await Service().ProcessSendMailAsync(mail);

            result.FailureCode.Should().Be(MailFailureCode.MappingIncomplete);
            AssertFailure(await Respond(Service(), Fresh(mail)), MailFailureCode.MappingIncomplete,
                "The mail is missing its template or server configuration.");
        }

        /// <summary>Clears what an earlier send in the same test recorded, and returns the mail.</summary>
        private MailToBeSent Fresh(MailToBeSent mail)
        {
            _messages.Invocations.Clear();
            _notified.Clear();
            _attempts.Clear();
            return mail;
        }

        [Fact]
        public async Task E3_UnregisteredProvider_IsProviderNotRegistered()
        {
            using var _ = InTenant();

            var response = await Respond(Service(), AMail((MailServiceProvider)99));

            AssertFailure(response, MailFailureCode.ProviderNotRegistered, NewText(MailFailureCode.ProviderNotRegistered));
        }

        public static TheoryData<Exception> AttachmentFailures() => new()
        {
            new MailAttachmentException("Attachment 'file-123' has no Download grant for principal p-9"),
            new HttpRequestException("GET https://storage.example/file-123?sig=abc failed"),
            new TaskCanceledException("download of file-123 timed out"),
            new InvalidOperationException("storage driver failed for file-123")
        };

        [Theory]
        [MemberData(nameof(AttachmentFailures))]
        public async Task E4_AnyAttachmentResolverException_IsAttachmentFailed_AndNeverEscapes(Exception failure)
        {
            // C4: any exception, a 400 rather than a 500, and no file id in the event or the response.
            using var _ = InTenant();
            _attachments
                .Setup(a => a.ResolveAsync(It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(failure);
            var mail = AMail();
            mail.Attachments = ["file-123"];

            var response = await Respond(Service(), mail);

            AssertFailure(response, MailFailureCode.AttachmentFailed, NewText(MailFailureCode.AttachmentFailed));
            string.Join(" ", response.Errors!.Values).Should().NotContain("file-123");
            _mailKit!.Sessions.Should().BeEmpty();
            _log.Lines.Should().ContainSingle(l => l.StartsWith("MAIL FAILED (attachments)", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData(nameof(Blocks.Secrets.SecretNotFoundException), MailFailureCode.CredentialFailed)]
        [InlineData(nameof(Blocks.Secrets.SecretAccessDeniedException), MailFailureCode.CredentialFailed)]
        [InlineData(nameof(Blocks.Secrets.SecretValidationException), MailFailureCode.CredentialFailed)]
        [InlineData(nameof(InvalidOperationException), MailFailureCode.CredentialFailed)]
        [InlineData(nameof(Blocks.Secrets.SecretVaultException), MailFailureCode.VaultUnavailable)]
        public async Task E5_E6_PasswordThatCannotBeRead_IsCredentialFailedOrVaultUnavailable(string failure, string code)
        {
            // H5: classes credential and unexpected, and vault_unavailable; no SMTP connection.
            using var _ = InTenant();
            _secrets = MailSecretsTestDoubles.Throwing(Reference, MailSecretsTestDoubles.SecretFailure(failure, Reference));
            var mail = AMail();
            mail.MailServerConfiguration.AccountPassword = "";
            mail.MailServerConfiguration.AccountPasswordReference = Reference;

            var response = await Respond(Service(), mail);

            AssertFailure(response, code, NewText(code));
            _mailKit!.Sessions.Should().BeEmpty();
        }

        [Fact]
        public async Task E7_InvalidOffice365Record_IsConfigInvalid()
        {
            using var _ = InTenant();
            var mail = AGraphMail();
            mail.MailServerConfiguration.TenantId = null;

            var response = await Respond(Service(), mail);

            AssertFailure(response, MailFailureCode.O365ConfigInvalid, NewText(MailFailureCode.O365ConfigInvalid));
        }

        [Fact]
        public async Task E8_GraphTokenFailure_IsTokenAcquisitionFailed_WithoutTheEntraText()
        {
            // Example 1 (the bug report): the code reaches the caller; AADSTS text does not.
            using var _ = InTenant();
            var graph = Graph(new InvalidOperationException("AADSTS90002: Tenant 'contoso-tenant' not found."));
            var sender = new Office365MailSender(graph.Object, new ScriptedOffice365SmtpClient(_o365Log, _time), NullLogger<Office365MailSender>.Instance);

            var response = await Respond(Service(sender), AGraphMail());

            AssertFailure(response, MailFailureCode.O365TokenAcquisitionFailed, NewText(MailFailureCode.O365TokenAcquisitionFailed));
            response.Errors!["Send"].Should().NotContain("AADSTS");
            Events.Single().Error.Should().NotContain("AADSTS");
        }

        [Fact]
        public async Task E9_Office365SmtpFailure_KeepsTheSmtpText()
        {
            using var _ = InTenant();
            _script = (_, s) => s.FailAuthenticate = new AuthenticationException("535 5.7.139 Authentication unsuccessful");

            var response = await Respond(Service(), AMail(MailServiceProvider.Office365Smtp));

            AssertFailure(response, MailFailureCode.O365AuthenticationFailed, SmtpText);
        }

        [Theory]
        [InlineData(MailServiceProvider.AmazonSes)]
        [InlineData(MailServiceProvider.Zoho)]
        [InlineData(MailServiceProvider.Gmail)]
        public async Task E10_MailKitFailure_KeepsTheSmtpText(MailServiceProvider provider)
        {
            using var _ = InTenant();
            _script = (_, s) => s.FailAuthenticate = new AuthenticationException("535 5.7.8 bad credentials");

            var response = await Respond(Service(), AMail(provider));

            AssertFailure(response, MailFailureCode.SmtpAuthenticationFailed, SmtpText);
        }

        [Fact]
        public async Task E11_SystemNetFailure_KeepsTheSmtpText()
        {
            using var _ = InTenant();
            _netFailure = new System.Net.Mail.SmtpException(System.Net.Mail.SmtpStatusCode.MustIssueStartTlsFirst, "5.7.0 Authentication required");
            var mail = AMail(MailServiceProvider.Gmail);
            mail.MailServerConfiguration.SmtpClient = global::Mail.DomainService.Entities.SmtpClient.MsMailKit;

            var response = await Respond(Service(), mail);

            AssertFailure(response, MailFailureCode.SmtpAuthenticationFailed, SmtpText);
        }

        [Fact]
        public async Task E11a_AFailureBeforeTheMessageWasHandedOver_NamesItsCode()
        {
            // MicrosoftSmtpClient's "sender not added" branch cannot be reached today (the sender is
            // always added), so the orchestrator's half of E11a is pinned with a sender returning it.
            using var _ = InTenant();
            var sender = Sender();
            sender.Setup(s => s.SendAsync(It.IsAny<MailToBeSent>(), It.IsAny<MailBody>()))
                  .ReturnsAsync(MailSendResult.Failed(MailFailureCode.MessageInvalid));

            var response = await Respond(Service(sender.Object), AMail());

            AssertFailure(response, MailFailureCode.MessageInvalid, NewText(MailFailureCode.MessageInvalid));
        }

        public static TheoryData<string, string> ParseCases()
        {
            var cases = new TheoryData<string, string>();
            foreach (var transport in new[] { "mailkit", "systemnet", "office365smtp" })
            {
                foreach (var field in new[] { "to", "cc", "bcc", "replyTo", "sender" })
                {
                    cases.Add(transport, field);
                }
            }

            return cases;
        }

        [Theory]
        [MemberData(nameof(ParseCases))]
        public async Task E12_AnUnparsableAddress_IsMessageInvalid_ReportedOnceAndNeverRethrown(string transport, string field)
        {
            // C1, C12, Example 3: was HTTP 500 with no event; now one event, one notice, one log line.
            using var _ = InTenant();
            const string bad = "not an address";
            var mail = transport == "office365smtp" ? AMail(MailServiceProvider.Office365Smtp) : AMail(MailServiceProvider.AmazonSes);
            if (transport == "systemnet")
            {
                mail.MailServerConfiguration.SmtpClient = global::Mail.DomainService.Entities.SmtpClient.MsMailKit;
            }

            switch (field)
            {
                case "to": mail.To = [bad]; break;
                case "cc": mail.Cc = [bad]; break;
                case "bcc": mail.Bcc = [bad]; break;
                case "replyTo": mail.ReplyTo = [bad]; break;
                default: mail.MailServerConfiguration.SenderAddress = bad; break;
            }

            var response = await Respond(Service(), mail);

            AssertFailure(response, MailFailureCode.MessageInvalid, NewText(MailFailureCode.MessageInvalid));
            string.Join(" ", response.Errors!.Values).Should().NotContain(bad);
            Events.Single().Error.Should().NotContain(bad);
            _mailKit!.Sessions.Should().BeEmpty("the message is composed before any connection");
            _o365Smtp!.Sessions.Should().BeEmpty();
            AssertOneExceptionLine(MailFailureCode.MessageInvalid);
        }

        private void AssertOneExceptionLine(string code)
        {
            var errors = _log.Lines.Where(l => l.Contains("MAIL FAILED", StringComparison.Ordinal)).ToList();
            errors.Should().ContainSingle();
            errors[0].Should().StartWith($"MAIL FAILED (exception): itemId={MailId} correlationId=corr-1 failureCode={code} exceptionType=");
        }

        [Fact]
        public async Task E13_ASenderThatThrowsAnythingElse_IsSendFailed_OnceAndNeverRetried()
        {
            // C2, C12, P4.
            using var _ = InTenant();
            var sender = Sender();
            sender.Setup(s => s.SendAsync(It.IsAny<MailToBeSent>(), It.IsAny<MailBody>()))
                  .ThrowsAsync(new InvalidOperationException("transport bug"));

            var response = await Respond(Service(sender.Object), AMail());

            AssertFailure(response, MailFailureCode.SendFailed, NewText(MailFailureCode.SendFailed));
            sender.Verify(s => s.SendAsync(It.IsAny<MailToBeSent>(), It.IsAny<MailBody>()), Times.Once);
            AssertOneExceptionLine(MailFailureCode.SendFailed);
        }

        [Fact]
        public async Task E13_ABlankAddressOnSystemNet_IsSendFailed_NotMessageInvalid()
        {
            // A blank address throws ArgumentException, which the classifier does not widen to E12.
            using var _ = InTenant();
            var mail = AMail(MailServiceProvider.Zoho);
            mail.MailServerConfiguration.SmtpClient = global::Mail.DomainService.Entities.SmtpClient.MsMailKit;
            mail.MailServerConfiguration.SenderAddress = "";

            var response = await Respond(Service(), mail);

            AssertFailure(response, MailFailureCode.SendFailed, NewText(MailFailureCode.SendFailed));
        }

        [Fact]
        public void ThrownExceptions_AreClassifiedNarrowly()
        {
            SendMailService.ClassifyThrown(new MimeKit.ParseException("bad", 0, 0)).Should().Be(MailFailureCode.MessageInvalid);
            SendMailService.ClassifyThrown(new FormatException("bad")).Should().Be(MailFailureCode.MessageInvalid);
            SendMailService.ClassifyThrown(new ArgumentException("blank")).Should().Be(MailFailureCode.SendFailed);
            SendMailService.ClassifyThrown(new ArgumentNullException("address")).Should().Be(MailFailureCode.SendFailed);
            SendMailService.ClassifyThrown(new InvalidOperationException()).Should().Be(MailFailureCode.SendFailed);
        }

        // ------------------------------------------------------------------ success and the critical path

        [Fact]
        public async Task Success_IsUnchanged_AndTheEventHasNoCode()
        {
            // H7, H11, Example 7.
            using var _ = InTenant();

            var response = await Respond(Service(), AMail());

            response.IsSuccess.Should().BeTrue();
            response.Errors.Should().BeNullOrEmpty();
            var published = Events.Should().ContainSingle().Subject;
            published.IsSuccess.Should().BeTrue();
            published.Error.Should().BeNull();
            published.FailureCode.Should().BeNull();
            _notified.Should().BeEmpty();

            // Phase 2 H1, H2: one Sent row with the configuration's sender, the To list and the rendered subject.
            var row = AssertAttempt(MailStatus.Sent, null, null);
            row.From.Should().Be("no-reply@example.com");
            row.To.Should().Be("someone@example.com");
            row.Subject.Should().Be("Hello");
            row.MailServerConfigurationId.Should().Be("cfg-1");
            row.Provider.Should().Be("Zoho");
            row.IsTestMail.Should().BeFalse();
        }

        [Fact]
        public async Task StatusPublishingDisabled_StillReturnsTheCode_AndPublishesNothing()
        {
            // C5.
            using var _ = InTenant();
            _statusOptions.Enabled = false;

            var response = await Respond(Service(), AMail((MailServiceProvider)99));

            response.Errors!["Code"].Should().Be(MailFailureCode.ProviderNotRegistered);
            Events.Should().BeEmpty();

            // Phase 2 H3: the row is written whether or not the event is published.
            AssertAttempt(MailStatus.Failed, MailFailureCode.ProviderNotRegistered, NewText(MailFailureCode.ProviderNotRegistered));
        }

        [Fact]
        public async Task AMailboxThatCannotBeWritten_ChangesNeitherTheResponseTheEventNorTheNotification()
        {
            // Phase 2 C1: the real recorder over a database that throws; the send reports exactly as before.
            using var _ = InTenant();
            var database = new Mock<IDbContextProvider>();
            database.Setup(d => d.GetDatabase(It.IsAny<string>())).Throws(new TimeoutException("mailbox down"));
            var recorderLog = new LevelLogger<MailAttemptRecorder>();
            _recorder = new MailAttemptRecorder(database.Object, Mock.Of<IMailAttemptIndex>(), recorderLog);

            var failed = await Respond(Service(), AMail((MailServiceProvider)99));
            AssertFailureReported(failed, MailFailureCode.ProviderNotRegistered, NewText(MailFailureCode.ProviderNotRegistered));

            var sent = await Respond(Service(), Fresh(AMail()));
            sent.IsSuccess.Should().BeTrue();
            Events.Should().ContainSingle().Which.IsSuccess.Should().BeTrue();
            recorderLog.Containing("MAIL ATTEMPT NOT RECORDED").Should().HaveCount(2);
        }

        [Fact]
        public async Task AFailingPublish_ChangesNeitherTheResponseNorTheCode()
        {
            // C6.
            using var _ = InTenant();
            _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<MailSentEvent>>())).ThrowsAsync(new InvalidOperationException("queue down"));

            var failed = await Respond(Service(), AMail((MailServiceProvider)99));
            var sent = await Respond(Service(), AMail());

            failed.Errors!["Code"].Should().Be(MailFailureCode.ProviderNotRegistered);
            sent.IsSuccess.Should().BeTrue();
        }

        [Fact]
        public async Task AFailedTestMail_ReturnsItsCode_AfterOneConnectAttempt_AndNotifiesNoOne()
        {
            // C7, Example 2 for a test mail.
            using var _ = InTenant();
            _script = (_, s) => s.FailBeforeTcp = new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused);

            var response = await Respond(Service(), AMail(MailServiceProvider.Zoho, test: true));

            response.Errors!["Code"].Should().Be(MailFailureCode.SmtpConnectFailed);
            _mailKit!.Sessions.Should().ContainSingle();
            Events.Single().FailureCode.Should().Be(MailFailureCode.SmtpConnectFailed);
            _notified.Should().BeEmpty();

            // Phase 2 H5: the test mail's row is flagged.
            AssertAttempt(MailStatus.Failed, MailFailureCode.SmtpConnectFailed, SmtpText)
                .IsTestMail.Should().BeTrue();
        }

        [Fact]
        public async Task AnHttpValidationRejection_IsUnchanged()
        {
            // C10, D13, D23: the field errors, no Code, no event, no notification.
            using var _ = InTenant();

            var response = await Respond(Service(), AMail(), new ValidationResult([new ValidationFailure("To", "bad recipient")]));

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().Equal(new Dictionary<string, string> { ["To"] = "bad recipient" });
            Events.Should().BeEmpty();
            _notified.Should().BeEmpty();
            // Phase 2 C4: an HTTP validation rejection writes no row.
            _attempts.Rows.Should().BeEmpty();
        }

        [Fact]
        public async Task E1_AQueuedRejection_KeepsItsText_AndAddsTheCode()
        {
            // H10, D23: the event text is unchanged; FailureCode and Ids.failureCode are added.
            using var _ = InTenant();

            await Service().ReportRejectedAsync(AMail(), "The purpose and language combination does not exist.");

            var published = Events.Should().ContainSingle().Subject;
            published.Error.Should().Be("The mail was rejected: The purpose and language combination does not exist.");
            published.FailureCode.Should().Be(MailFailureCode.ValidationRejected);
            _notified.Single().Ids!["failureCode"].Should().Be(MailFailureCode.ValidationRejected);

            // Phase 2 H4: a Failed row with the code and the unchanged event text.
            AssertAttempt(MailStatus.Failed, MailFailureCode.ValidationRejected,
                "The mail was rejected: The purpose and language combination does not exist.");
        }

        // ------------------------------------------------------------------ C3 sentinels

        public static TheoryData<string> SentinelExits() => new()
        {
            "E2", "E3", "E4", "E5", "E6", "E7", "E8", "E9", "E10", "E11", "E12", "E13"
        };

        [Theory]
        [MemberData(nameof(SentinelExits))]
        public async Task NoExceptionReplyAddressSecretOrFileTextReachesTheCaller(string exit)
        {
            // C3 (E1 is excluded by D23): sentinels planted in every text a failure carries.
            using var _ = InTenant();
            const string s = "SENTINEL-7f3a";
            var mail = AMail();
            mail.To = [$"{s.ToLowerInvariant()}@example.com"];
            mail.Attachments = [$"file-{s}"];
            SendMailService service;

            switch (exit)
            {
                case "E2":
                    mail.MailServerConfiguration = null!;
                    service = Service();
                    break;
                case "E3":
                    mail.MailServerConfiguration.Provider = (MailServiceProvider)99;
                    service = Service();
                    break;
                case "E4":
                    _attachments.Setup(a => a.ResolveAsync(It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
                                .ThrowsAsync(new MailAttachmentException($"Attachment 'file-{s}' does not exist"));
                    service = Service();
                    break;
                case "E5":
                case "E6":
                    var reference = $"ref-{s}";
                    _secrets = MailSecretsTestDoubles.Throwing(reference, MailSecretsTestDoubles.SecretFailure(
                        exit == "E5" ? nameof(Blocks.Secrets.SecretNotFoundException) : nameof(Blocks.Secrets.SecretVaultException), reference));
                    mail.MailServerConfiguration.AccountPassword = "";
                    mail.MailServerConfiguration.AccountPasswordReference = reference;
                    service = Service();
                    break;
                case "E7":
                    mail = Sentinelled(AGraphMail(), s);
                    mail.MailServerConfiguration.ClientId = null;
                    service = Service();
                    break;
                case "E8":
                    mail = Sentinelled(AGraphMail(), s);
                    mail.MailServerConfiguration.ClientId = $"client-{s}";
                    service = Service(new Office365MailSender(Graph(new InvalidOperationException($"AADSTS700016 {s}")).Object,
                        new ScriptedOffice365SmtpClient(_o365Log, _time), NullLogger<Office365MailSender>.Instance));
                    break;
                case "E9":
                    mail = Sentinelled(AMail(MailServiceProvider.Office365Smtp), s);
                    _script = (_, x) => x.FailSend = new MailKit.Net.Smtp.SmtpCommandException(
                        MailKit.Net.Smtp.SmtpErrorCode.RecipientNotAccepted, MailKit.Net.Smtp.SmtpStatusCode.MailboxUnavailable, $"550 {s}");
                    service = Service();
                    break;
                case "E10":
                    _script = (_, x) => x.FailSend = new MailKit.Net.Smtp.SmtpCommandException(
                        MailKit.Net.Smtp.SmtpErrorCode.RecipientNotAccepted, MailKit.Net.Smtp.SmtpStatusCode.MailboxUnavailable, $"550 {s}");
                    service = Service();
                    break;
                case "E11":
                    mail.MailServerConfiguration.SmtpClient = global::Mail.DomainService.Entities.SmtpClient.MsMailKit;
                    _netFailure = new System.Net.Mail.SmtpException(System.Net.Mail.SmtpStatusCode.TransactionFailed, $"554 {s}");
                    service = Service();
                    break;
                case "E12":
                    mail.ReplyTo = [$"not an address {s}"];
                    service = Service();
                    break;
                default:
                    var throwing = Sender();
                    throwing.Setup(x => x.SendAsync(It.IsAny<MailToBeSent>(), It.IsAny<MailBody>())).ThrowsAsync(new InvalidOperationException(s));
                    service = Service(throwing.Object);
                    break;
            }

            if (exit != "E4")
            {
                mail.Attachments = [];
            }

            var response = await Respond(service, mail);

            response.IsSuccess.Should().BeFalse();
            var visible = string.Join(" | ",
                response.Errors!.Keys.Concat(response.Errors!.Values)
                    .Concat(Events.SelectMany(e => new[] { e.Error, e.FailureCode }))
                    .Concat(_notified.SelectMany(n => n.Ids!.Values))
                    .Concat(_notified.Select(n => n.Title + n.Description)));
            visible.Should().NotContainEquivalentOf(s);
            response.Errors!["Code"].Should().MatchRegex("^[A-Z0-9_]+$");
        }

        private static MailToBeSent Sentinelled(MailToBeSent mail, string sentinel)
        {
            mail.To = [$"{sentinel.ToLowerInvariant()}@example.com"];
            return mail;
        }

        // ------------------------------------------------------------------ doubles

        /// <summary>The real System.Net sender with a transport that throws what the test sets, or sends.</summary>
        private sealed class ThrowingNetSmtpClient(Func<Exception?> failure)
            : MicrosoftSmtpClient(NullLogger<MicrosoftSmtpClient>.Instance, new ConfigurationBuilder().Build())
        {
            protected override INetSmtpClient CreateSmtpClient(MailServerConfiguration config) => new Transport(failure());

            private sealed class Transport(Exception? failure) : INetSmtpClient
            {
                public Task SendMailAsync(System.Net.Mail.MailMessage message) =>
                    failure is null ? Task.CompletedTask : Task.FromException(failure);

                public void Dispose()
                {
                    // Nothing to release.
                }
            }
        }
    }
}
