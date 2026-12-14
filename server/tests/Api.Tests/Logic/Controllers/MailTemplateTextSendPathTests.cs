using Blocks.Genesis;
using Api.Controllers.Logic;
using EmailTemplate = Blocks.Genesis.Entities.Os.EmailTemplate;
using FluentAssertions;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails;
using Mail.DomainService.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Moq;
using Logic.TestSupport;

namespace Api.Tests.Logic.Controllers
{
    /// <summary>
    /// #402 N1 on the Api's entry points: <c>Mail/Send</c> and <c>Mail/SendToAny</c> (test mail), through the real
    /// <see cref="MailService"/> and <see cref="EmailValidator"/>. A template without a subject or body is a 400 and nothing
    /// is sent; a complete template is sent as before. The controller half (7 cases) of the cut-off
    /// <c>Mail/MailTemplateTextSendPathTests</c>; its queue consumer half (3 cases) runs in
    /// <c>Workers.Tests/Logic/MailTemplateQueueSendTests</c>.
    /// </summary>
    public sealed class MailTemplateTextSendPathTests : IDisposable
    {
        private const string Caller = "caller@app.test";
        private const string NoSubject = "The email template for this purpose and language has no subject.";
        private const string NoBody = "The email template for this purpose and language has no body.";

        private readonly Mock<IMailRepository> _repository = new();
        private readonly Mock<ISendMailService> _sender = new();
        private readonly CapturingLogger<MailService> _logger = new();
        private EmailTemplate _template = Template("Welcome {{name}}", "<p>Hello</p>");

        public MailTemplateTextSendPathTests()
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

        [Fact]
        public async Task H9_H10_Send_CompleteTemplate_IsSentAsBefore()
        {
            var result = await new MailController(Service()).Send(Send());

            var ok = result.Should().BeOfType<OkObjectResult>().Subject;
            ok.Value.Should().BeOfType<BaseMutationResponse>().Which.IsSuccess.Should().BeTrue();
            _sender.Verify(s => s.ProcessSendMailAsync(It.Is<MailToBeSent>(m =>
                m.EmailTemplate.TemplateSubject == "Welcome {{name}}" && m.SubjectDataContext["name"] == "A")), Times.Once);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public async Task C6_C8_Send_TemplateWithoutSubject_Is400WithOnlyTheSubjectError(string? subject)
        {
            _template = Template(subject, "<p>Hello</p>");

            var result = await new MailController(Service()).Send(Send());

            var badRequest = result.Should().BeOfType<BadRequestObjectResult>().Subject;
            var body = badRequest.Value.Should().BeOfType<BaseMutationResponse>().Subject;
            body.IsSuccess.Should().BeFalse();
            body.Errors.Should().BeEquivalentTo(new Dictionary<string, string> { ["TemplateSubject"] = NoSubject });
            NothingWasSent();
        }

        [Fact]
        public async Task C7_C9_Send_TemplateWithoutBody_Is400WithOnlyTheBodyError()
        {
            _template = Template("Welcome", null);
            var request = Send();
            request.BodyDataContext = new() { ["name"] = "A" };

            var result = await new MailController(Service()).Send(request);

            result.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().BeOfType<BaseMutationResponse>()
                .Which.Errors.Should().BeEquivalentTo(new Dictionary<string, string> { ["TemplateBody"] = NoBody });
            NothingWasSent();
        }

        [Fact]
        public async Task C10_SendToAny_TestMailToTheCaller_WithoutSubject_Is400()
        {
            _template = Template(null, "<p>Hello</p>");

            var result = await new MailController(Service()).SendToAny(
                new SendMailToAny { IsTestMail = true, Purpose = "welcome", Language = "en", To = [Caller] });

            result.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().BeOfType<BaseMutationResponse>()
                .Which.Errors.Should().BeEquivalentTo(new Dictionary<string, string> { ["TemplateSubject"] = NoSubject });
            NothingWasSent();
        }

        [Fact]
        public async Task H11_SendToAny_TestMailToTheCaller_CompleteTemplate_IsSent()
        {
            var result = await new MailController(Service()).SendToAny(
                new SendMailToAny { IsTestMail = true, Purpose = "welcome", Language = "en", To = [Caller] });

            result.Should().BeOfType<OkObjectResult>();
            _sender.Verify(s => s.ProcessSendMailAsync(It.Is<MailToBeSent>(m => m.IsTestMail)), Times.Once);
        }
    }
}
