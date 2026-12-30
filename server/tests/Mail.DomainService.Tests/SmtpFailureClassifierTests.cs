using System.Net.Sockets;
using FluentAssertions;
using Mail.DomainService.Mails;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using NetSmtpException = System.Net.Mail.SmtpException;
using NetSmtpStatusCode = System.Net.Mail.SmtpStatusCode;

namespace Mail.DomainService.Tests
{
    /// <summary>
    /// #377 §6.6, H3, H4, C11, C17: the SMTP tables for Amazon SES, Zoho and Gmail.
    /// </summary>
    public class SmtpFailureClassifierTests
    {
        private const string Connect = "connect";
        private const string Authenticate = "authenticate";
        private const string Send = "send";
        private const string Disconnect = "disconnect";

        private static SmtpCommandException Command(SmtpErrorCode error, int status) =>
            new(error, (SmtpStatusCode)status, "reply text that is never read");

        public static TheoryData<Exception, string, string> MailKitCases() => new()
        {
            { new AuthenticationException("535 5.7.8 bad credentials"), Authenticate, MailFailureCode.SmtpAuthenticationFailed },
            { new SslHandshakeException("handshake"), Connect, MailFailureCode.SmtpTlsFailed },
            { new System.Security.Authentication.AuthenticationException("tls"), Connect, MailFailureCode.SmtpTlsFailed },

            // C17: 4xx throttling wins over RecipientNotAccepted / SenderNotAccepted.
            { Command(SmtpErrorCode.RecipientNotAccepted, 421), Send, MailFailureCode.SmtpThrottled },
            { Command(SmtpErrorCode.RecipientNotAccepted, 450), Send, MailFailureCode.SmtpThrottled },
            { Command(SmtpErrorCode.RecipientNotAccepted, 452), Send, MailFailureCode.SmtpThrottled },
            { Command(SmtpErrorCode.RecipientNotAccepted, 454), Send, MailFailureCode.SmtpThrottled },
            { Command(SmtpErrorCode.SenderNotAccepted, 421), Send, MailFailureCode.SmtpThrottled },
            { Command(SmtpErrorCode.SenderNotAccepted, 450), Send, MailFailureCode.SmtpThrottled },
            { Command(SmtpErrorCode.SenderNotAccepted, 452), Send, MailFailureCode.SmtpThrottled },
            { Command(SmtpErrorCode.SenderNotAccepted, 454), Send, MailFailureCode.SmtpThrottled },
            { Command(SmtpErrorCode.UnexpectedStatusCode, 454), Authenticate, MailFailureCode.SmtpThrottled },

            // Another 4xx is not a rejection.
            { Command(SmtpErrorCode.RecipientNotAccepted, 451), Send, MailFailureCode.SmtpFailed },
            { Command(SmtpErrorCode.SenderNotAccepted, 451), Send, MailFailureCode.SmtpFailed },

            // 5xx rejections.
            { Command(SmtpErrorCode.RecipientNotAccepted, 550), Send, MailFailureCode.SmtpRecipientRejected },
            { Command(SmtpErrorCode.RecipientNotAccepted, 553), Send, MailFailureCode.SmtpRecipientRejected },
            { Command(SmtpErrorCode.SenderNotAccepted, 550), Send, MailFailureCode.SmtpSenderRejected },
            { Command(SmtpErrorCode.SenderNotAccepted, 553), Send, MailFailureCode.SmtpSenderRejected },
            { Command(SmtpErrorCode.MessageNotAccepted, 554), Send, MailFailureCode.SmtpFailed },

            // Connect-stage transport failures.
            { new SocketException((int)SocketError.ConnectionRefused), Connect, MailFailureCode.SmtpConnectFailed },
            { new IOException("broken"), Connect, MailFailureCode.SmtpConnectFailed },
            { new TimeoutException(), Connect, MailFailureCode.SmtpConnectFailed },
            { new OperationCanceledException(), Connect, MailFailureCode.SmtpConnectFailed },
            { new TaskCanceledException(), Connect, MailFailureCode.SmtpConnectFailed },
            { new ServiceNotConnectedException(), Connect, MailFailureCode.SmtpConnectFailed },
            { new SmtpProtocolException("unexpected disconnect"), Connect, MailFailureCode.SmtpConnectFailed },

            // The same types after connect are ambiguous.
            { new SmtpProtocolException("unexpected disconnect"), Authenticate, MailFailureCode.SmtpFailed },
            { new SmtpProtocolException("unexpected disconnect"), Send, MailFailureCode.SmtpFailed },
            { new IOException("broken"), Send, MailFailureCode.SmtpFailed },
            { new OperationCanceledException(), Authenticate, MailFailureCode.SmtpFailed },
            { new SocketException((int)SocketError.ConnectionReset), Disconnect, MailFailureCode.SmtpFailed },
            { new IOException("broken"), Disconnect, MailFailureCode.SmtpFailed },
            { new InvalidOperationException("anything else"), Send, MailFailureCode.SmtpFailed }
        };

        [Theory]
        [MemberData(nameof(MailKitCases))]
        public void MailKit(Exception exception, string stage, string expected)
        {
            SmtpFailureClassifier.ClassifyMailKit(exception, stage).Should().Be(expected);
        }

        public static TheoryData<Exception, string> SystemNetCases() => new()
        {
            { new System.Net.Mail.SmtpFailedRecipientException(NetSmtpStatusCode.MailboxUnavailable, "someone@example.com"), MailFailureCode.SmtpRecipientRejected },
            {
                new System.Net.Mail.SmtpFailedRecipientsException(
                    "all refused",
                    [new System.Net.Mail.SmtpFailedRecipientException(NetSmtpStatusCode.MailboxUnavailable, "someone@example.com")]),
                MailFailureCode.SmtpRecipientRejected
            },
            { new NetSmtpException("tls", new System.Security.Authentication.AuthenticationException("handshake")), MailFailureCode.SmtpTlsFailed },

            // H4: System.Net reports a refused AUTH at MAIL FROM as 530; 535 if it surfaces.
            { new NetSmtpException(NetSmtpStatusCode.MustIssueStartTlsFirst, "5.7.0 Authentication required"), MailFailureCode.SmtpAuthenticationFailed },
            { new NetSmtpException((NetSmtpStatusCode)535, "5.7.8 bad credentials"), MailFailureCode.SmtpAuthenticationFailed },

            { new NetSmtpException(NetSmtpStatusCode.ServiceNotAvailable, "421"), MailFailureCode.SmtpThrottled },
            { new NetSmtpException(NetSmtpStatusCode.MailboxBusy, "450"), MailFailureCode.SmtpThrottled },
            { new NetSmtpException(NetSmtpStatusCode.InsufficientStorage, "452"), MailFailureCode.SmtpThrottled },
            { new NetSmtpException((NetSmtpStatusCode)454, "Throttling failure"), MailFailureCode.SmtpThrottled },

            { new NetSmtpException("failure sending mail", new SocketException((int)SocketError.ConnectionRefused)), MailFailureCode.SmtpConnectFailed },
            { new NetSmtpException("failure sending mail", new IOException("broken")), MailFailureCode.SmtpConnectFailed },

            { new NetSmtpException(NetSmtpStatusCode.TransactionFailed, "554"), MailFailureCode.SmtpFailed },
            { new NetSmtpException(NetSmtpStatusCode.LocalErrorInProcessing, "451"), MailFailureCode.SmtpFailed },
            { new InvalidOperationException("anything else"), MailFailureCode.SmtpFailed }
        };

        [Theory]
        [MemberData(nameof(SystemNetCases))]
        public void SystemNet(Exception exception, string expected)
        {
            SmtpFailureClassifier.ClassifySystemNet(exception).Should().Be(expected);
        }

        [Fact]
        public void ACodeNeverCarriesTheReplyText()
        {
            var exception = new NetSmtpException((NetSmtpStatusCode)554, "sentinel-reply-1f2e");

            SmtpFailureClassifier.ClassifySystemNet(exception).Should().NotContain("sentinel");
            SmtpFailureClassifier.ClassifyMailKit(new SmtpCommandException(SmtpErrorCode.MessageNotAccepted, (SmtpStatusCode)554, "sentinel-reply-1f2e"), Send)
                .Should().NotContain("sentinel");
        }
    }
}
