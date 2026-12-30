using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace Mail.DomainService.Mails
{
    /// <summary>
    /// Maps an SMTP failure of the Amazon SES, Zoho and Gmail senders onto a <see cref="MailFailureCode"/>.
    /// </summary>
    /// <remarks>
    /// The same rule as <c>Office365SmtpClient.Classify</c>: typed exception first, status code
    /// second, and anything ambiguous falls to <see cref="MailFailureCode.SmtpFailed"/>. Reply text
    /// is never read: it is not reliable enough to branch on, and a confidently wrong code sends an
    /// operator to fix the wrong thing.
    /// </remarks>
    internal static class SmtpFailureClassifier
    {
        /// <summary>A MailKit failure, at the stage of <c>SmtpConnectRetryPolicy</c> it happened in.</summary>
        public static string ClassifyMailKit(Exception exception, string stage) => exception switch
        {
            AuthenticationException => MailFailureCode.SmtpAuthenticationFailed,
            SslHandshakeException or System.Security.Authentication.AuthenticationException => MailFailureCode.SmtpTlsFailed,

            // Before the sender and recipient rules: MailKit sets RecipientNotAccepted or
            // SenderNotAccepted for any refused RCPT TO or MAIL FROM, and SES, Zoho and Gmail refuse
            // those with a 4xx while the account is rate-limited (SES: "454 Throttling failure").
            SmtpCommandException command when IsThrottling((int)command.StatusCode) => MailFailureCode.SmtpThrottled,
            SmtpCommandException { ErrorCode: SmtpErrorCode.RecipientNotAccepted } command when IsPermanent((int)command.StatusCode)
                => MailFailureCode.SmtpRecipientRejected,
            SmtpCommandException { ErrorCode: SmtpErrorCode.SenderNotAccepted } command when IsPermanent((int)command.StatusCode)
                => MailFailureCode.SmtpSenderRejected,

            // The failures SmtpConnectRetryPolicy.IsTransient treats as transient at connect time.
            SocketException or IOException or TimeoutException or OperationCanceledException
                or ServiceNotConnectedException or SmtpProtocolException
                when stage == SmtpConnectRetryPolicy.ConnectStage => MailFailureCode.SmtpConnectFailed,

            _ => MailFailureCode.SmtpFailed
        };

        /// <summary>A System.Net.Mail failure.</summary>
        public static string ClassifySystemNet(Exception exception) => exception switch
        {
            // Also covers SmtpFailedRecipientsException, which derives from it.
            System.Net.Mail.SmtpFailedRecipientException => MailFailureCode.SmtpRecipientRejected,
            System.Net.Mail.SmtpException { InnerException: System.Security.Authentication.AuthenticationException }
                => MailFailureCode.SmtpTlsFailed,

            // System.Net does not throw when AUTH is refused: it carries on unauthenticated and the
            // server then refuses MAIL FROM with 530 ("authentication required"). The client always
            // sets EnableSsl, so 530 cannot mean "STARTTLS not issued" here.
            System.Net.Mail.SmtpException smtp when (int)smtp.StatusCode is 530 or 535 => MailFailureCode.SmtpAuthenticationFailed,
            System.Net.Mail.SmtpException smtp when IsThrottling((int)smtp.StatusCode) => MailFailureCode.SmtpThrottled,
            System.Net.Mail.SmtpException { InnerException: SocketException or IOException } => MailFailureCode.SmtpConnectFailed,
            _ => MailFailureCode.SmtpFailed
        };

        private static bool IsThrottling(int status) => status is 421 or 450 or 452 or 454;

        private static bool IsPermanent(int status) => status is >= 500 and < 600;
    }
}
