using FluentAssertions;
using Mail.DomainService.Mails;
using Mail.DomainService.Mails.Recording;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Composition;

/// <summary>
/// Story #373 Phase 2 H19: the Api's <see cref="SendMailService"/> gets the mailbox attempt recorder. The parameter is
/// optional, so a missing registration would build the host and silently record nothing.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class MailAttemptRecorderCompositionTests(ApiFactory api)
{
    [Fact]
    public void The_api_send_service_records_every_attempt()
    {
        var send = api.Services.GetRequiredService<ISendMailService>();

        var service = send.Should().BeOfType<SendMailService>().Subject;
        service.AttemptRecorder.Should().BeOfType<MailAttemptRecorder>()
            .And.BeSameAs(api.Services.GetRequiredService<IMailAttemptRecorder>());
        api.Services.GetRequiredService<IMailAttemptIndex>().Should().BeOfType<MailAttemptIndex>();
    }
}
