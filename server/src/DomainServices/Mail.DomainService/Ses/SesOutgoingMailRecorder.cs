using Blocks.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Mail.DomainService.Mails.Recording;
using MongoDB.Driver;

namespace Mail.DomainService.Ses
{
    /// <summary>Records the outgoing mail status an SES event reports (one row per recipient).</summary>
    public interface ISesOutgoingMailRecorder
    {
        Task RecordAsync(SesEventNotification? sesEvent, string tenantId);
    }

    /// <summary>
    /// The old MailBoxSyncService's <c>SyncOutgoingAsync</c> and <c>MailRepository.InsertAsync</c>: one
    /// <c>MailBoxEntitys</c> row per recipient (<c>IsInbound: false</c>, no mailbox id), inserted through the data access
    /// rules of the <c>MailBoxEntity</c> schema, in the tenant's database. Same rows, same collection, as before.
    /// </summary>
    public sealed class SesOutgoingMailRecorder(IDbContextProvider dbContextProvider, IBlocksDataAccess dataAccess) : ISesOutgoingMailRecorder
    {
        private const string CallSite = "MailBoxSync.MailRepository.Insert";

        public async Task RecordAsync(SesEventNotification? sesEvent, string tenantId)
        {
            if (sesEvent?.Mail?.MessageId == null)
                return;

            var mailId = MailIdOf(sesEvent.Mail);
            var date = EventDate(sesEvent);
            foreach (var recipient in sesEvent.Mail.Destination ?? [])
            {
                var subject = sesEvent.Mail.Headers?.FirstOrDefault(h => h.Name?.Equals("Subject", StringComparison.OrdinalIgnoreCase) == true)?.Value;
                var body = sesEvent.Mail.Headers?.FirstOrDefault(h => h.Name?.Equals("X-Mail-Body", StringComparison.OrdinalIgnoreCase) == true)?.Value;

                var entity = new MailBoxEntity
                {
                    ItemId = Guid.NewGuid().ToString(),
                    MessageId = sesEvent.Mail.MessageId,
                    From = sesEvent.Mail.Source,
                    To = recipient,
                    Date = date,
                    Status = MapStatus(sesEvent),
                    Error = ExtractError(sesEvent),
                    Subject = subject,
                    Body = body,
                    IsInbound = false,
                    MailId = mailId
                };

                await InsertAsync(entity, tenantId).ConfigureAwait(false);
            }
        }

        private async Task InsertAsync(MailBoxEntity mail, string tenantId)
        {
            var mailCollection = dbContextProvider.GetDatabase(tenantId).GetCollection<MailBoxEntity>($"{nameof(MailBoxEntity)}s");
            if (!await dataAccess.InsertAllowedAsync(LogicSchemas.MailBoxEntity, CallSite, tenantId).ConfigureAwait(false))
                throw new UnauthorizedAccessException("Mailbox mail create is not allowed by the data access policy.");
            await dataAccess.PrepareWriteAsync(LogicSchemas.MailBoxEntity, mail, isInsert: true, CallSite, tenantId).ConfigureAwait(false);
            await mailCollection.InsertOneAsync(mail).ConfigureAwait(false);
        }

        /// <summary>
        /// The mail id the send put in <c>X-Blocks-Mail-Id</c>, so this row joins the mail's attempt row. Only a GUID
        /// is taken (mail ids are GUIDs); anything else leaves the row grouped by its SES message id, as before.
        /// </summary>
        private static string? MailIdOf(SesMail mail)
        {
            var value = mail.Headers?.FirstOrDefault(h => h.Name?.Equals(MailAttemptRecorder.MailIdHeader, StringComparison.OrdinalIgnoreCase) == true)?.Value;
            return Guid.TryParse(value, out _) ? value : null;
        }

        /// <summary>
        /// When the event itself happened: the delivery, bounce or complaint time, so a mail's rows order by event.
        /// Send, Reject and any other event, and an event without its own time, keep the SES accept time.
        /// </summary>
        private static DateTime EventDate(SesEventNotification ses)
        {
            DateTime? own = ses.EventType switch
            {
                "Delivery" => ses.Delivery?.Timestamp,
                "Bounce" => ses.Bounce?.Timestamp,
                "Complaint" => ses.Complaint?.Timestamp,
                _ => null
            };

            return own is { } value && value != DateTime.MinValue ? value : ses.Mail.Timestamp;
        }

        private static MailStatus MapStatus(SesEventNotification ses)
        {
            return ses.EventType switch
            {
                "Send" => MailStatus.Sent,
                "Delivery" => MailStatus.Delivered,
                "Bounce" => MailStatus.Bounced,
                "Complaint" => MailStatus.Complained,
                "Reject" => MailStatus.Rejected,
                _ => MailStatus.Unknown
            };
        }

        private static string? ExtractError(SesEventNotification ses)
        {
            if (ses.Bounce?.BouncedRecipients?.Any() == true)
                return ses.Bounce.BouncedRecipients[0].DiagnosticCode;

            return null;
        }
    }
}
