using Mail.DomainService.Entities;

namespace Mail.DomainService.Mails
{
    public interface ISendMailService
    {
        /// <summary>Sends the mail passed in memory (nothing is stored). Returns false when the send did not succeed.</summary>
        Task<bool> ProcessSendMailAsync(MailToBeSent mailToBeSent);

        /// <summary>
        /// A mail rejected before sending (validation): publishes the failed status event and tells the tenant admins,
        /// as a failed send does. For queued mails, whose producer gets no response to read the rejection from.
        /// </summary>
        Task ReportRejectedAsync(MailToBeSent mailToBeSent, string reason);
    }
}
