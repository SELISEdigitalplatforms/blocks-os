using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Mail.DomainService.Entities;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace Mail.DomainService.Mails.Recording;

/// <summary>
/// Writes the mailbox row of one send attempt (story #373, spec §6.2). Never throws: a row that cannot be written is
/// logged and the send goes on unchanged.
/// </summary>
public sealed partial class MailAttemptRecorder(
    IDbContextProvider dbContextProvider,
    IMailAttemptIndex index,
    ILogger<MailAttemptRecorder> logger,
    TimeProvider? timeProvider = null) : IMailAttemptRecorder
{
    /// <summary>
    /// The header the SMTP clients add next to <c>X-Tenant-Id</c> when the configuration sends SES notification
    /// headers. SES echoes it in every event of the mail, and <c>SesOutgoingMailRecorder</c> stores it in the row's
    /// <c>MailId</c>, so the SES rows join the attempt row.
    /// </summary>
    public const string MailIdHeader = "X-Blocks-Mail-Id";

    private const string CollectionName = nameof(MailBoxEntity) + "s";
    private const string NoException = "none";
    private const string RecipientSeparator = ", ";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task RecordAsync(MailToBeSent mail, string? errorText, string? failureCode)
    {
        ArgumentNullException.ThrowIfNull(mail);

        var tenantId = BlocksContext.GetContext()?.TenantId;
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(mail.ItemId))
        {
            LogNotRecorded(logger, null, mail.ItemId, NoException);
            return;
        }

        try
        {
            var row = Row(mail, errorText, failureCode, _time.GetUtcNow().UtcDateTime);
            var database = dbContextProvider.GetDatabase(tenantId)
                ?? throw new InvalidOperationException("No database for the tenant in the send's context.");

            // In the background and at most once per tenant per process: an index build never holds a send.
            index.EnsureInBackground(tenantId);

            // A system audit row (D15): written directly, outside the data access policy, so a sender without
            // mailbox write permission still leaves its trace.
            await database.GetCollection<MailBoxEntity>(CollectionName).InsertOneAsync(row).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogNotRecorded(logger, ex, mail.ItemId, ex.GetType().Name);
        }
    }

    /// <summary>
    /// The metadata of the attempt and nothing else: no body, MIME, data context, attachment, Cc or Bcc. The mail id
    /// is the row id, the message id and the mail id, so the reads find it by any of them.
    /// </summary>
    internal static MailBoxEntity Row(MailToBeSent mail, string? errorText, string? failureCode, DateTime date)
    {
        var configuration = mail.MailServerConfiguration;
        var template = mail.EmailTemplate;
        var failed = errorText is not null || failureCode is not null;

        return new MailBoxEntity
        {
            ItemId = mail.ItemId,
            MessageId = mail.ItemId,
            MailId = mail.ItemId,
            IsInbound = false,
            Status = failed ? MailStatus.Failed : MailStatus.Sent,
            Date = date,
            From = configuration?.SenderAddress!,
            To = string.Join(RecipientSeparator, mail.To ?? []),
            Subject = template?.TemplateSubject is null ? null! : SendMailService.BuildSubject(template.TemplateSubject, mail.SubjectDataContext),
            MailServerConfigurationId = configuration?.ItemId,
            Purpose = mail.Name,
            Language = mail.Language,
            Provider = configuration?.Provider.ToString(),
            FailureCode = failureCode,
            Error = errorText!,
            IsTestMail = mail.IsTestMail,
            CorrelationId = mail.CorrelationId,
            Body = null!,
            RawMime = null!,
        };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "MAIL ATTEMPT NOT RECORDED: itemId={ItemId} exceptionType={ExceptionType}")]
    private static partial void LogNotRecorded(ILogger logger, Exception? exception, string? itemId, string exceptionType);
}
