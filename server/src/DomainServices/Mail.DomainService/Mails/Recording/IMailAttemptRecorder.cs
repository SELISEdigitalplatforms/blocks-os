using Mail.DomainService.Entities;

namespace Mail.DomainService.Mails.Recording;

/// <summary>Records every send attempt, sent or failed, as one metadata-only row in the tenant's mailbox.</summary>
public interface IMailAttemptRecorder
{
    /// <summary>
    /// Inserts the attempt row of <paramref name="mail"/>: <c>Sent</c> when <paramref name="errorText"/> and
    /// <paramref name="failureCode"/> are null, otherwise <c>Failed</c> with both. Never throws; a row that cannot be
    /// written is logged as a Warning and the send's result is unchanged.
    /// </summary>
    Task RecordAsync(MailToBeSent mail, string? errorText, string? failureCode);
}
