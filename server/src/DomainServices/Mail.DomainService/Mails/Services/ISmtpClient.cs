using Mail.DomainService.Entities;

namespace Mail.DomainService.Mails
{
    public interface ISmtpClient
    {
        /// <summary>
        /// Sends the mail. A failure after the client was handed the message comes back with its
        /// code and <see cref="MailSendResult.IsSmtpTransportFailure"/> set.
        /// </summary>
        Task<MailSendResult> SendAsync(MailToBeSent mailToBeSent, MailBody mailBody);
    }
}
