using Blocks.Genesis;
using EmailTemplate = Blocks.Genesis.Entities.Os.EmailTemplate;
using FluentAssertions;
using Mail.DomainService.Entities;
using Mail.DomainService.Dtos;
using Mail.DomainService.Mails;
using Mail.DomainService.Mails.Strategies;
using Mail.DomainService.Services;
using Mail.DomainService.Shared.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Logic.Worker.Consumers.Mail;
using Logic.TestSupport;

namespace Workers.Tests.LogicHost
{
    /// <summary>
    /// #402 N1 on the queue entry point: the worker's <see cref="SendConsumer"/>, through the real <see cref="MailService"/> and
    /// <see cref="EmailValidator"/>. A template without a subject or body is a logged rejection and nothing is sent; a
    /// complete template is sent as before. The consumer half (3 cases) of the cut-off <c>Mail/MailTemplateTextSendPathTests</c>;
    /// its <c>Mail/Send</c> and <c>Mail/SendToAny</c> half (7 cases) tests the Api's MailController and moves with the Api.
    /// </summary>
    public sealed class MailTemplateQueueSendTests : IDisposable
    {
        private const string Caller = "caller@app.test";
        private const string NoSubject = "The email template for this purpose and language has no subject.";
        private const string NoBody = "The email template for this purpose and language has no body.";

        private readonly Mock<IMailRepository> _repository = new();
        private readonly Mock<ISendMailService> _sender = new();
        private readonly CapturingLogger<MailService> _logger = new();
        private EmailTemplate _template = Template("Welcome {{name}}", "<p>Hello</p>");

        public MailTemplateQueueSendTests()
        {
            BlocksContext.SetContext(BlocksContext.Create("t1", [], "caller-user", true, "/api/mail", "default", DateTime.UtcNow.AddMinutes(5),
                Caller, [], "caller", "", "Caller", "token", "t1"));
            _repository.Setup(r => r.GetEmailAdressOfUsers(It.IsAny<IEnumerable<string>>()))
                .ReturnsAsync((IEnumerable<string> users) => users?.ToList() ?? []);
            ServeTemplateAndConfiguration();
            _sender.Setup(s => s.ProcessSendMailAsync(It.IsAny<MailToBeSent>())).ReturnsAsync(MailSendResult.Success());
        }

        public void Dispose() => BlocksContext.ClearContext();

        /// <summary>
        /// The only coupling to how MailService looks the template and configuration up (the organization-aware
        /// selection from #406): any organization gets this test's template and its configuration.
        /// </summary>
        private void ServeTemplateAndConfiguration()
        {
            _repository.Setup(r => r.GetEmailTemplateForOrganizationAsync("welcome", "en", It.IsAny<string>()))
                .ReturnsAsync(() => new EmailTemplateChoice(_template, []));
            _repository.Setup(r => r.GetMailServerConfigurationForSendAsync(It.IsAny<string?>(), It.IsAny<string>()))
                .ReturnsAsync(new MailServerConfigurationChoice(new MailServerConfiguration { ItemId = "c1" }, MailConfigurationSource.Template));
        }

        private static EmailTemplate Template(string? subject, string? body) =>
            new() { ItemId = "t1", Name = "welcome", Language = "en", TemplateSubject = subject!, TemplateBody = body! };

        private MailService Service() => new(
            new EmailValidator(new CommonEmailValidator(_repository.Object), Options.Create(new MailAttachmentOptions { ValidateAttachmentsExist = false })),
            Mock.Of<IMessageClient>(),
            _repository.Object,
            _sender.Object,
            _logger);

        private static SendMail Send() => new()
        {
            Purpose = "welcome",
            Language = "en",
            To = ["user-1"],
            SubjectDataContext = new() { ["name"] = "A" },
        };

        private void NothingWasSent() => _sender.Verify(s => s.ProcessSendMailAsync(It.IsAny<MailToBeSent>()), Times.Never);


        [Theory]
        [InlineData(null, "<p>Hello</p>", "TemplateSubject: " + NoSubject)]
        [InlineData("Welcome", null, "TemplateBody: " + NoBody)]
        public async Task C11_QueueConsumer_TemplateWithoutSubjectOrBody_LogsTheRejection_CompletesAndSendsNothing(
            string? subject, string? body, string reason)
        {
            _template = Template(subject, body);

            var consume = () => new SendConsumer(Service()).Consume(Send());

            await consume.Should().NotThrowAsync();
            _logger.Lines.Should().ContainSingle(l => l.StartsWith("MAIL REJECTED (validation):"))
                .Which.Should().Contain(reason);
            NothingWasSent();
        }

        [Fact]
        public async Task QueueConsumer_Rejection_IsReportedAsAFailedStatusAndToTheAdmins()
        {
            _template = Template(null, "<p>Hello</p>");

            await new SendConsumer(Service()).Consume(Send());

            _sender.Verify(s => s.ReportRejectedAsync(
                It.Is<MailToBeSent>(m => m.Name == "welcome" && m.Language == "en"),
                It.Is<string>(reason => reason.Contains(NoSubject))), Times.Once);
            NothingWasSent();
        }

        [Fact]
        public async Task HttpSend_Rejection_IsReturnedToTheCaller_AndNotReportedAgain()
        {
            _template = Template(null, "<p>Hello</p>");

            var response = await Service().ProcessMailAsync(Send());

            response.IsSuccess.Should().BeFalse();
            _sender.Verify(s => s.ReportRejectedAsync(It.IsAny<MailToBeSent>(), It.IsAny<string>()), Times.Never);
        }

        /// <summary>
        /// #377 C16: the real send pipeline behind the consumer, with a sender or an attachment
        /// download that throws. The consumer returns normally, so the message is acknowledged
        /// rather than dead-lettered or nacked, and the failure goes out on the status event.
        /// </summary>
        [Theory]
        [InlineData("sender")]
        [InlineData("attachment")]
        public async Task C16_QueueConsumer_AThrownSend_IsReportedAndTheMessageCompletes(string failingStep)
        {
            _repository.Setup(r => r.GetMailServerConfigurationForSendAsync(It.IsAny<string?>(), It.IsAny<string>()))
                .ReturnsAsync(new MailServerConfigurationChoice(
                    new MailServerConfiguration { ItemId = "c1", Provider = MailServiceProvider.Zoho, AccountPassword = "pass" },
                    MailConfigurationSource.Template));
            var sender = new Mock<IOutboundMailSender>();
            sender.SetupGet(s => s.Provider).Returns(MailServiceProvider.Zoho);
            sender.Setup(s => s.SendAsync(It.IsAny<MailToBeSent>(), It.IsAny<MailBody>()))
                .ThrowsAsync(new MimeKit.ParseException("bad address", 0, 0));
            var attachments = new Mock<IMailAttachmentResolver>();
            var resolve = attachments.Setup(a => a.ResolveAsync(It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()));
            if (failingStep == "attachment") resolve.ThrowsAsync(new TaskCanceledException("download timed out"));
            else resolve.ReturnsAsync([]);
            var messages = new Mock<IMessageClient>();
            var sendService = new SendMailService(
                NullLogger<SendMailService>.Instance,
                _repository.Object,
                new OutboundMailSenderRegistry([sender.Object]),
                new MailSendResolvers(attachments.Object, MailSecretsTestDoubles.PasswordResolver()),
                messages.Object,
                Options.Create(new MailStatusEventOptions()));
            var service = new MailService(
                new EmailValidator(new CommonEmailValidator(_repository.Object), Options.Create(new MailAttachmentOptions { ValidateAttachmentsExist = false })),
                Mock.Of<IMessageClient>(),
                _repository.Object,
                sendService,
                _logger);
            var request = Send();
            request.Attachments = ["file-1"];

            var consume = () => new SendConsumer(service).Consume(request);

            await consume.Should().NotThrowAsync();
            var published = messages.Invocations
                .Select(i => i.Arguments.FirstOrDefault())
                .OfType<ConsumerMessage<MailSentEvent>>()
                .Should().ContainSingle().Subject.Payload;
            published.IsSuccess.Should().BeFalse();
            published.FailureCode.Should().Be(failingStep == "attachment" ? MailFailureCode.AttachmentFailed : MailFailureCode.MessageInvalid);
        }

        [Fact]
        public async Task H10_QueuedRejection_ReturnsTheSameFieldErrorsAsBefore_WithNoCode()
        {
            // D23: only the status event gains a code; the (discarded) queued response is unchanged.
            _template = Template(null, "<p>Hello</p>");

            var response = await Service().ProcessQueuedMailAsync(Send());

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().Equal(new Dictionary<string, string> { ["TemplateSubject"] = NoSubject });
        }

        [Fact]
        public async Task H12_QueueConsumer_CompleteTemplate_IsSent()
        {
            await new SendConsumer(Service()).Consume(Send());

            _sender.Verify(s => s.ProcessSendMailAsync(It.IsAny<MailToBeSent>()), Times.Once);
            _logger.Lines.Should().NotContain(l => l.StartsWith("MAIL REJECTED"));
        }
    }
}
