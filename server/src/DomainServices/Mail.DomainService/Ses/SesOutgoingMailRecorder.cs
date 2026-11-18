using Blocks.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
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
                    Date = sesEvent.Mail.Timestamp,
                    Status = MapStatus(sesEvent),
                    Error = ExtractError(sesEvent),
                    Subject = subject,
                    Body = body,
                    IsInbound = false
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
