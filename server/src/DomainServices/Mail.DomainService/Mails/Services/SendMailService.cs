using Blocks.Genesis;
using Blocks.Notifications;
using Mail.DomainService.Dtos;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails.Recording;
using Mail.DomainService.Mails.Strategies;
using Mail.DomainService.Services;
using Mail.DomainService.Shared.Enums;
using Mail.DomainService.Utilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net;

namespace Mail.DomainService.Mails
{
    /// <summary>
    /// The two lookups a send makes in other stores right before the mail is handed to its sender:
    /// the attachments (file storage) and the account password (Blocks Secrets), and the mailbox
    /// record it writes for every attempt (story #373). Grouped so <see cref="SendMailService"/>
    /// takes them as one dependency.
    /// </summary>
    public sealed class MailSendResolvers
    {
        public MailSendResolvers(
            IMailAttachmentResolver attachments,
            IMailPasswordResolver password,
            IMailAttemptRecorder? attempts = null,
            IPlatformMailConfigurationSource? platform = null)
        {
            ArgumentNullException.ThrowIfNull(attachments);
            ArgumentNullException.ThrowIfNull(password);

            Attachments = attachments;
            Password = password;
            Attempts = attempts;
            Platform = platform;
        }

        /// <summary>The root tenant's platform record for a project's copy of it. Null only in unit tests of other parts.</summary>
        public IPlatformMailConfigurationSource? Platform { get; }

        public IMailAttachmentResolver Attachments { get; }

        public IMailPasswordResolver Password { get; }

        /// <summary>Null only where no recorder is registered (unit tests of other parts).</summary>
        public IMailAttemptRecorder? Attempts { get; }
    }

    public class SendMailService : ISendMailService
    {
        /// <summary>
        /// The status event text of a failure an SMTP client reported after it was handed the
        /// message. Unchanged, because consumers already match on it. The reason is not in this
        /// text but in <see cref="MailSentEvent.FailureCode"/> (and the caller's response), which is
        /// safe to publish because a code is a constant and never carries exception, reply,
        /// address or secret text.
        /// </summary>
        private const string FailedToAcceptError = "The SMTP server did not accept the message.";

        /// <summary>The status event text of a mail that reached the send step without its template or configuration. Unchanged.</summary>
        private const string MappingIncompleteError = "The mail is missing its template or server configuration.";

        private readonly ILogger<SendMailService> _logger;
        private readonly IMailRepository _mailRepository;
        private readonly IOutboundMailSenderRegistry _senderRegistry;
        private readonly IMailAttachmentResolver _attachmentResolver;
        private readonly IMessageClient _messageClient;
        private readonly MailStatusEventOptions _statusEventOptions;
        private readonly IMailPasswordResolver _passwordResolver;
        private readonly IBuiltInNotificationSender? _builtIn;
        private readonly IMailAttemptRecorder? _attemptRecorder;
        private readonly IPlatformMailConfigurationSource? _platform;

        public SendMailService(
            ILogger<SendMailService> logger,
            IMailRepository mailRepository,
            IOutboundMailSenderRegistry senderRegistry,
            MailSendResolvers resolvers,
            IMessageClient messageClient,
            IOptions<MailStatusEventOptions> statusEventOptions,
            IBuiltInNotificationSender? builtInNotifications = null
        )
        {
            ArgumentNullException.ThrowIfNull(resolvers);

            _logger = logger;
            _mailRepository = mailRepository;
            _senderRegistry = senderRegistry;
            _attachmentResolver = resolvers.Attachments;
            _messageClient = messageClient;
            _statusEventOptions = statusEventOptions.Value;
            _passwordResolver = resolvers.Password;
            _builtIn = builtInNotifications;
            _attemptRecorder = resolvers.Attempts;
            _platform = resolvers.Platform;
        }

        /// <summary>The recorder the host injected; null only when none is registered (composition tests).</summary>
        internal IMailAttemptRecorder? AttemptRecorder => _attemptRecorder;

        public async Task<MailSendResult> ProcessSendMailAsync(MailToBeSent mailToBeSent)
        {
            var result = await SendCoreAsync(mailToBeSent);
            if (!result.Succeeded)
            {
                await NotifyAdminsAsync(mailToBeSent, result.FailureCode!);
            }

            return result;
        }

        public async Task ReportRejectedAsync(MailToBeSent mailToBeSent, string reason)
        {
            ArgumentNullException.ThrowIfNull(mailToBeSent);

            // The text keeps the validator's messages, as it always has; only the code is added.
            await PublishStatusAsync(mailToBeSent, 0, $"The mail was rejected: {reason}", MailFailureCode.ValidationRejected);
            await NotifyAdminsAsync(mailToBeSent, MailFailureCode.ValidationRejected);
        }

        /// <summary>
        /// A mail was not sent: tell the tenant admins (built-in <c>logic-mail-send-failed</c>). This path only
        /// posts to the Notifier; it never sends a mail, so a failing mail cannot start a mail loop. Test mails
        /// are skipped (the caller already sees that result). Ids, the purpose and the failure code only: no
        /// address, no body.
        /// </summary>
        private async Task NotifyAdminsAsync(MailToBeSent mail, string failureCode)
        {
            if (_builtIn is null || mail.IsTestMail) return;

            try
            {
                var tenantId = BlocksContext.GetContext()?.TenantId;
                if (string.IsNullOrWhiteSpace(tenantId)) return;

                await _builtIn.SendToTenantAdminsAsync(
                    tenantId,
                    BuiltInNotificationNames.MailSendFailed,
                    new BuiltInNotificationPayload(
                        "MailSendFailed",
                        "Mail not sent",
                        "An outgoing mail was not sent. Check the mail template and the mail server settings.",
                        IsSuccess: false,
                        Ids: new Dictionary<string, string?>
                        {
                            ["mailId"] = mail.ItemId,
                            ["purpose"] = mail.Name,
                            ["language"] = mail.Language,
                            ["failureCode"] = failureCode
                        }),
                    throttleKey: mail.Name);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Could not notify the admins about mail {MailId} ({ExceptionType})", mail.ItemId, ex.GetType().Name);
            }
        }

        private async Task<MailSendResult> SendCoreAsync(MailToBeSent mailToBeSent)
        {
            if (mailToBeSent.MailServerConfiguration is null || mailToBeSent.EmailTemplate is null)
            {
                _logger.LogError(
                    "MAIL FAILED (incomplete): itemId={ItemId} purpose={Purpose} language={Language} is missing its {Missing}. The purpose and language pair did not resolve when the mail was mapped.",
                    mailToBeSent.ItemId,
                    mailToBeSent.Name,
                    mailToBeSent.Language,
                    mailToBeSent.MailServerConfiguration is null ? nameof(mailToBeSent.MailServerConfiguration) : nameof(mailToBeSent.EmailTemplate));
                await PublishStatusAsync(mailToBeSent, 0, MappingIncompleteError, MailFailureCode.MappingIncomplete);
                return MailSendResult.Failed(MailFailureCode.MappingIncomplete);
            }

            // A project's copy of the platform record carries no transport or credential: the root tenant's record
            // stands in for it, with its credential read in the root tenant. Before the provider is chosen, because
            // the provider is the root record's too.
            // Always assigned here, so a value that arrived with the request or a queue message is never used.
            mailToBeSent.CredentialTenantId = null;
            if (_platform is not null)
            {
                var effective = await _platform.ResolveAsync(mailToBeSent.MailServerConfiguration).ConfigureAwait(false);
                mailToBeSent.MailServerConfiguration = effective.Configuration;
                mailToBeSent.CredentialTenantId = effective.CredentialTenantId;
            }

            // A project's copy of the platform record carries no transport or credential: the root tenant's record
            // stands in for it, with its credential read in the root tenant. Before the provider is chosen, because
            // the provider is the root record's too.
            // Always assigned here, so a value that arrived with the request or a queue message is never used.
            mailToBeSent.CredentialTenantId = null;
            if (_platform is not null)
            {
                var effective = await _platform.ResolveAsync(mailToBeSent.MailServerConfiguration).ConfigureAwait(false);
                mailToBeSent.MailServerConfiguration = effective.Configuration;
                mailToBeSent.CredentialTenantId = effective.CredentialTenantId;
            }

            // Provider first, before any transport is resolved. An unregistered provider is a
            // controlled failure here rather than a null reference escaping this method: the
            // resolver used to hand back null and the send dereferenced it, which took down the
            // consumer instead of reporting the send.
            if (!_senderRegistry.TryResolve(mailToBeSent.MailServerConfiguration.Provider, out var sender))
            {
                _logger.LogError(
                    "MAIL FAILED (provider): itemId={ItemId} has provider {Provider}, which no outbound sender is registered for. No secret or network access was attempted.",
                    mailToBeSent.ItemId,
                    mailToBeSent.MailServerConfiguration.Provider);
                return await FailAsync(mailToBeSent, 0, MailSendResult.Failed(MailFailureCode.ProviderNotRegistered));
            }

            var mailBody = BuildMailBody(mailToBeSent);
            if (!await TryResolveAttachmentsAsync(mailToBeSent, mailBody))
            {
                return await FailAsync(mailToBeSent, 0, MailSendResult.Failed(MailFailureCode.AttachmentFailed));
            }

            // Last, after every check that can fail without it, so a send that fails for another
            // reason costs no secret read. Once per send attempt; nothing is cached across sends.
            var configuration = mailToBeSent.MailServerConfiguration;
            var storedPassword = configuration.AccountPassword;
            if (configuration.AuthenticationType == MailAuthenticationType.Password)
            {
                var resolved = await _passwordResolver.ResolveAsync(configuration, mailToBeSent.CredentialTenantId ?? BlocksContext.GetContext()?.TenantId);
                if (!resolved.Succeeded)
                {
                    // Ids, the failure class and the exception type only: never the password, the
                    // reference id or the exception message (which carries the reference id).
                    _logger.LogError(
                        "MAIL FAILED (credential): itemId={ItemId} configId={ConfigId} failureClass={FailureClass} exceptionType={ExceptionType}. The account password could not be read from Blocks Secrets; no SMTP connection was attempted.",
                        mailToBeSent.ItemId,
                        configuration.ItemId,
                        resolved.FailureClass,
                        resolved.ExceptionType ?? MailLog.None);
                    return await FailAsync(mailToBeSent, mailBody.Attachments.Count, MailSendResult.Failed(PasswordFailureCode(resolved.FailureClass)));
                }

                // In memory only, for this one send; put back below so the plaintext does not
                // outlive the send on the record.
                configuration.AccountPassword = resolved.Password!;
            }

            MailSendResult result;
            Exception? thrown = null;
            try
            {
                result = await sender.SendAsync(mailToBeSent, mailBody);
            }
            catch (Exception ex)
            {
                // Caught once, here, so a sender that throws (an address it cannot parse, or
                // anything else) is reported like any other failure instead of escaping as a 500
                // or a dead-lettered queue message. Never re-attempted.
                thrown = ex;
                result = MailSendResult.Failed(ClassifyThrown(ex));
            }
            finally
            {
                configuration.AccountPassword = storedPassword;
            }

            LogSendOutcome(mailToBeSent, mailBody.Attachments.Count, sender.EmitsOwnFailureDiagnostic, result, thrown);
            await PublishStatusAsync(mailToBeSent, mailBody.Attachments.Count, EventError(result), result.FailureCode);

            return result;
        }

        /// <summary>
        /// Resolves the mail's attachments onto <paramref name="mailBody"/>. False, after logging,
        /// when they cannot be resolved: sending the mail without its attachment is the failure
        /// this change exists to remove, so an unresolvable attachment fails the whole send.
        /// </summary>
        private async Task<bool> TryResolveAttachmentsAsync(MailToBeSent mailToBeSent, MailBody mailBody)
        {
            try
            {
                mailBody.Attachments = await _attachmentResolver.ResolveAsync(mailToBeSent.Attachments);
                return true;
            }
            catch (Exception ex)
            {
                // Any exception, not only MailAttachmentException: a storage download that fails or
                // times out (HttpRequestException, TaskCanceledException) must be reported, not
                // escape as a 500. Nothing cancels a send from outside, so a cancellation here is
                // that timeout. The log keeps the resolver's own message; the event and the
                // response get only the code, because that message names file and principal ids.
                _logger.LogError(
                    ex,
                    "MAIL FAILED (attachments): itemId={ItemId} correlationId={CorrelationId} purpose={Purpose} reason={Reason}",
                    mailToBeSent.ItemId,
                    mailToBeSent.CorrelationId,
                    mailToBeSent.Name,
                    AttachmentFailureReason(ex));
                return false;
            }
        }

        /// <summary>The resolver's own message, or only the type name for any other exception.</summary>
        private static string AttachmentFailureReason(Exception exception) =>
            exception is MailAttachmentException ? exception.Message : exception.GetType().Name;

        /// <summary>The code of a password that could not be read, by its failure class.</summary>
        private static string PasswordFailureCode(string? failureClass) =>
            failureClass == MailPasswordResult.VaultUnavailable ? MailFailureCode.VaultUnavailable : MailFailureCode.CredentialFailed;

        /// <summary>
        /// The log of a send step: the usual summary, or, for a sender that threw, the one line
        /// for that failure (the generic summary is not written for it).
        /// </summary>
        private void LogSendOutcome(MailToBeSent mailToBeSent, int attachmentCount, bool senderLogsItsOwnFailure, MailSendResult result, Exception? thrown)
        {
            if (thrown is null)
            {
                LogOutcome(result.Succeeded, mailToBeSent, attachmentCount, senderLogsItsOwnFailure);
                return;
            }

            _logger.LogError(
                thrown,
                "MAIL FAILED (exception): itemId={ItemId} correlationId={CorrelationId} failureCode={FailureCode} exceptionType={ExceptionType}",
                mailToBeSent.ItemId,
                mailToBeSent.CorrelationId ?? MailLog.None,
                result.FailureCode,
                thrown.GetType().Name);
        }

        /// <summary>
        /// The code of an exception a sender threw. An address the composer cannot parse is a
        /// MimeKit <c>ParseException</c>, which is a <see cref="FormatException"/>, or a System.Net
        /// <see cref="FormatException"/>. Nothing wider: <see cref="ArgumentException"/> (a blank
        /// or null address) is also thrown by unrelated code, so it stays a plain send failure.
        /// Any <see cref="FormatException"/> counts (spec A4): the senders' only parsing is the
        /// composition of the message from the mail's addresses and texts, so a format error
        /// thrown from a send is a message that could not be built.
        /// </summary>
        internal static string ClassifyThrown(Exception exception) =>
            exception is FormatException ? MailFailureCode.MessageInvalid : MailFailureCode.SendFailed;

        /// <summary>
        /// The status event text of a failure: the unchanged SMTP text for an SMTP client that was
        /// handed the message, otherwise a sentence that names the code.
        /// </summary>
        private static string? EventError(MailSendResult result)
        {
            if (result.Succeeded)
            {
                return null;
            }

            return result.IsSmtpTransportFailure ? FailedToAcceptError : $"The mail was not sent ({result.FailureCode}).";
        }

        private async Task<MailSendResult> FailAsync(MailToBeSent mailToBeSent, int attachmentCount, MailSendResult result)
        {
            await PublishStatusAsync(mailToBeSent, attachmentCount, EventError(result), result.FailureCode);
            return result;
        }

        /// <summary>
        /// Tells whoever asked for the mail how it went. Every entry point funnels through here,
        /// so the API, the driver and both queue consumers all report identically. The attempt is
        /// recorded in the tenant's mailbox first, whether or not the event is published.
        /// </summary>
        private async Task PublishStatusAsync(MailToBeSent mail, int attachmentCount, string? error, string? failureCode)
        {
            if (_attemptRecorder is not null)
            {
                await _attemptRecorder.RecordAsync(mail, error, failureCode);
            }

            var itemId = mail.ItemId;
            var correlationId = mail.CorrelationId;
            if (!_statusEventOptions.Enabled)
            {
                _logger.LogDebug("MAIL STATUS EVENT skipped for itemId={ItemId}: publishing is disabled.", itemId);
                return;
            }

            try
            {
                await _messageClient.SendToConsumerAsync(new ConsumerMessage<MailSentEvent>
                {
                    ConsumerName = _statusEventOptions.QueueName,
                    Payload = new MailSentEvent
                    {
                        ItemId = itemId,
                        CorrelationId = correlationId,
                        IsSuccess = error is null,
                        Error = error,
                        FailureCode = failureCode,
                        Purpose = mail.Name,
                        Language = mail.Language,
                        To = mail.To ?? [],
                        AttachmentCount = attachmentCount,
                        SentOnUtc = DateTime.UtcNow
                    }
                });

                _logger.LogInformation(
                    "MAIL STATUS EVENT published to {Queue}: itemId={ItemId} correlationId={CorrelationId} success={IsSuccess} error={Error} failureCode={FailureCode}",
                    _statusEventOptions.QueueName, itemId, correlationId, error is null, error ?? MailLog.None, failureCode ?? MailLog.None);
            }
            catch (Exception ex)
            {
                // A mail that was already handed to the SMTP server must not be reported as failed
                // just because the status event could not be published. If this is firing for every
                // mail, the queue is almost certainly not declared in the host's MessageConfiguration.
                _logger.LogError(
                    ex,
                    "MAIL STATUS EVENT FAILED for itemId={ItemId} to queue {Queue}: {ExceptionType}: {Message}. The mail itself was unaffected. If this repeats for every mail, the queue is not declared in the host's MessageConfiguration.",
                    itemId,
                    _statusEventOptions.QueueName,
                    ex.GetType().Name,
                    ex.Message);
            }
        }

        /// <param name="senderAlreadyDiagnosed">
        /// Whether the sender has already emitted its own classified error for this failure. A
        /// provider-neutral flag rather than a check on the provider id, so this stays free of a
        /// per-provider branch: a sender that says nothing still gets the summary below, and one
        /// that classifies its own failures is not reported twice with two different stories.
        /// </param>
        private void LogOutcome(bool success, MailToBeSent mailToBeSent, int attachmentCount, bool senderAlreadyDiagnosed = false)
        {
            var logMessage = string.Format(
                "MAIL {0}:\nItemId: {1}\nCorrelationId: {2}\nTo: HIDDEN recipients ({3})\nSubject: {4}\nTime: {5}\nTemplate Name: {6}\nAttachments: {7}",
                success ? "SUCCESS" : "FAILED",
                mailToBeSent.ItemId,
                mailToBeSent.CorrelationId ?? MailLog.None,
                MailLog.Recipients(mailToBeSent.To),
                mailToBeSent.EmailTemplate.TemplateSubject,
                DateTime.Now,
                mailToBeSent.EmailTemplate.Name,
                attachmentCount);

            if (success)
            {
                _logger.LogInformation("{LogMessage}", logMessage);
            }
            else if (senderAlreadyDiagnosed)
            {
                // Downgraded, not suppressed: the summary still carries the subject, template and
                // attachment count that the sender's classified error does not, but it stops
                // competing with it as a second top-level failure for one send.
                _logger.LogInformation("{LogMessage}", logMessage);
            }
            else
            {
                // The SMTP client already logged the exception with the host and the type; this
                // line ties that to the mail id so the two can be found together.
                _logger.LogError("{LogMessage}", logMessage);
            }
        }

        public MailBody BuildMailBody(MailToBeSent mailToBeSent)
        {
            return new MailBody
            {
                Subject = BuildSubject(mailToBeSent.EmailTemplate.TemplateSubject, mailToBeSent.SubjectDataContext),
                Body = BuildBody(mailToBeSent.EmailTemplate.TemplateBody, mailToBeSent.BodyDataContext)
            };
        }

        public static string BuildBody(string templateBody, Dictionary<string, string> placeHolderValues)
        {
            var body = templateBody;

            foreach (var placeHolderValue in placeHolderValues ?? [])
            {
                body = body.Replace("{{" + placeHolderValue.Key + "}}", WebUtility.HtmlEncode(placeHolderValue.Value));
            }

            return body;
        }

        public static string BuildSubject(string templateSubject, Dictionary<string, string> placeHolderValues)
        {
            var body = templateSubject;

            foreach (var placeHolderValue in placeHolderValues ?? [])
            {
                body = body.Replace("{{" + placeHolderValue.Key + "}}", placeHolderValue.Value);
            }

            return body;
        }
    }
}
