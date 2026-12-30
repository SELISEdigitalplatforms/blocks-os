using Blocks.Genesis;
using FluentValidation;
using Mail.DomainService.Dtos;
using Mail.DomainService.Entities;
using Mail.DomainService.Services;
using Mail.DomainService.Utilities;
using Mail.DomainService.Shared.Enums;
using Microsoft.Extensions.Logging;
using Blocks.Genesis.Entities.Logic;
using EmailTemplate = Blocks.Genesis.Entities.Os.EmailTemplate;

namespace Mail.DomainService.Mails
{
    public class MailService : IMailService
    {
        /// <summary>The last language tried when no template exists in the requested one or the project default.</summary>
        public const string FallbackLanguage = "en-US";

        /// <summary>Which language the template was found in; logged as <c>languageSource</c> on the MAIL MAPPING line.</summary>
        internal static class LanguageSources
        {
            public const string Requested = "requested";
            public const string ProjectDefault = "project-default";
            public const string Fallback = "fallback";
            public const string Template = "template";
            public const string None = "none";
        }

        private readonly IValidator<MailToBeSent> _validator;
        private readonly IMessageClient _messageClient;
        private readonly IMailRepository _mailRepository;
        private readonly ISendMailService _sendMailService;
        private readonly ILogger<MailService> _logger;

        public MailService(
            IValidator<MailToBeSent> validator,
            IMessageClient messageClient,
            IMailRepository mailRepository,
            ISendMailService sendMailService,
            ILogger<MailService> logger
        )
        {
            _validator = validator;
            _messageClient = messageClient;
            _mailRepository = mailRepository;
            _sendMailService = sendMailService;
            _logger = logger;
        }

        public async Task<BaseMutationResponse> ProcessMailToAnyAsync(SendMailToAny request)
        {
            LogRequested("SendToAny", request);

            // The console's "send test mail" button: it may reach only the person pressing it.
            if (request?.IsTestMail == true && !await IsOnlyTheCallerAsync(request))
            {
                return new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string> { { "To", "A test mail can be sent only to your own email address." } }
                };
            }

            var isTestMail = request?.IsTestMail ?? false;
            var mailToBeSent = isTestMail && !string.IsNullOrWhiteSpace(request!.TemplateId)
                ? await MapTestTemplateAsync(request)
                : await MapAsync(request!, CallerOrganization(), false, isTestMail);
            return await ProcessMailSent(mailToBeSent);
        }

        public async Task<BaseMutationResponse> ProcessMailAsync(SendMail request)
        {
            ArgumentNullException.ThrowIfNull(request);

            var organizationId = await HttpSendOrganizationAsync(request).ConfigureAwait(false);
            return await ProcessSendMailAsync(request, organizationId, queued: false).ConfigureAwait(false);
        }

        // Queue producers (IAM invites, password resets, workflows, functions, ...) can set any context, so a queued
        // mail never takes its organization from the context: it uses the organization the message names, or the
        // Default organization when it names none. The template lookup falls back to the Default organization's.
        public Task<BaseMutationResponse> ProcessQueuedMailAsync(SendMail request) =>
            ProcessSendMailAsync(request, MailOrganization.Normalize(request.OrganizationId), queued: true);

        private async Task<BaseMutationResponse> ProcessSendMailAsync(SendMail request, string organizationId, bool queued)
        {
            LogRequested("Send", request);

            if (!request.SendPhoneNumberAsEmail)
            {
                return await ProcessMailSent(await MapAsync(request, organizationId, onlyUser: true), reportRejection: queued);
            }

            // Phone-as-email still reaches users only: each address must carry a user's phone number.
            // Before, this flag skipped the user check, so Send could mail any address.
            var to = await _mailRepository.GetPhoneRecipientsOfUsers(request.To ?? []);
            var cc = await _mailRepository.GetPhoneRecipientsOfUsers(request.Cc ?? []);
            var bcc = await _mailRepository.GetPhoneRecipientsOfUsers(request.Bcc ?? []);
            WarnIfRecipientsDropped("To", request.To, to);
            WarnIfRecipientsDropped("Cc", request.Cc, cc);
            WarnIfRecipientsDropped("Bcc", request.Bcc, bcc);
            request.To = to;
            request.Cc = cc;
            request.Bcc = bcc;

            return await ProcessMailSent(await MapAsync(request, organizationId, onlyUser: false), reportRejection: queued);
        }

        /// <summary>
        /// The organization in the caller's token, or the Default organization when it has none.
        /// </summary>
        private static string CallerOrganization() => MailOrganization.Normalize(BlocksContext.GetContext()?.OrganizationId);

        /// <summary>
        /// The organization a <c>Mail/Send</c> over HTTP is sent for. A caller of the Default organization (or without
        /// one) may name another organization of the project in <see cref="SendMail.OrganizationId"/>, the same callers
        /// that may already manage every organization's templates. A caller of any other organization always sends for
        /// its own, whatever the request names. An unknown or disabled organization is ignored, as every named one was
        /// before, so the mail still goes out with the Default organization's template.
        /// </summary>
        private async Task<string> HttpSendOrganizationAsync(SendMail request)
        {
            var caller = CallerOrganization();
            var requested = MailOrganization.Normalize(request.OrganizationId);
            if (caller != MailOrganization.Default || requested == MailOrganization.Default)
            {
                return caller;
            }

            if (await _mailRepository.OrganizationExistsEnabledAsync(requested).ConfigureAwait(false))
            {
                return requested;
            }

            _logger.LogWarning(
                "MAIL ORGANIZATION IGNORED: organization {RequestedOrganizationId} does not exist or is disabled; using the Default organization. correlationId={CorrelationId}",
                MailLog.SingleLine(requested),
                MailLog.SingleLine(request.CorrelationId ?? MailLog.None));
            return caller;
        }

        private async Task<bool> IsOnlyTheCallerAsync(BaseMailRequest request)
        {
            if (request.To is null || !request.To.Any())
            {
                return false;
            }

            var own = (await CallerEmailAsync())?.Trim();
            if (string.IsNullOrEmpty(own))
            {
                return false;
            }

            return request.To.Concat(request.Cc ?? []).Concat(request.Bcc ?? [])
                .All(address => string.Equals(address?.Trim(), own, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The caller's own address. IAM access tokens carry no email claim, so a Blocks user's address is
        /// read from their user record; only a third-party token brings a mapped email of its own.
        /// </summary>
        private async Task<string?> CallerEmailAsync()
        {
            var context = BlocksContext.GetContext();
            if (!string.IsNullOrWhiteSpace(context?.Email))
            {
                return context.Email;
            }

            if (string.IsNullOrWhiteSpace(context?.UserId))
            {
                return null;
            }

            // An impersonating console user is a user of the root tenant, not of the project it acts in:
            // the same tenant Genesis reads the caller's permissions from.
            var tenantId = context.Impersonated && !string.IsNullOrEmpty(context.OriginalTenantId)
                ? context.OriginalTenantId
                : context.TenantId;

            return string.IsNullOrWhiteSpace(tenantId)
                ? null
                : await _mailRepository.GetUserEmailAsync(tenantId, context.UserId);
        }

        private void LogRequested(string mode, BaseMailRequest? request)
        {
            _logger.LogInformation(
                "MAIL REQUESTED: mode={Mode} purpose={Purpose} language={Language} to={To} attachments={AttachmentCount} correlationId={CorrelationId}",
                mode,
                request?.Purpose,
                request?.Language,
                MailLog.Recipients(request?.To),
                MailLog.Count(request?.Attachments),
                request?.CorrelationId);
        }

        public Task<BaseMutationResponse> ProcessMailSent(MailToBeSent mailToBeSent) => ProcessMailSent(mailToBeSent, reportRejection: false);

        /// <param name="reportRejection">
        /// True for a queued mail: its producer reads no response, so a rejection is also published as the failed
        /// status event and sent to the tenant admins. An HTTP caller gets the errors in its response instead.
        /// </param>
        private async Task<BaseMutationResponse> ProcessMailSent(MailToBeSent mailToBeSent, bool reportRejection)
        {
            var validationResult = await _validator.ValidateAsync(mailToBeSent);
            if (!validationResult.IsValid)
            {
                // Validation errors used to be returned to the caller and nowhere else, so a report
                // of "the mail did not send" left nothing in the log to go on.
                _logger.LogError(
                    "MAIL REJECTED (validation): itemId={ItemId} purpose={Purpose} language={Language} correlationId={CorrelationId} reasons={Reasons}",
                    mailToBeSent.ItemId,
                    MailLog.SingleLine(mailToBeSent.Name),
                    MailLog.SingleLine(mailToBeSent.Language),
                    MailLog.SingleLine(mailToBeSent.CorrelationId),
                    MailLog.SingleLine(string.Join(" | ", validationResult.Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}"))));

                if (reportRejection && !mailToBeSent.IsTestMail)
                {
                    await _sendMailService.ReportRejectedAsync(
                        mailToBeSent,
                        string.Join(" | ", validationResult.Errors.Select(e => e.ErrorMessage).Distinct(StringComparer.Ordinal)));
                }

                return new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = validationResult.Errors.ToDictionary(x => x.PropertyName, x => x.ErrorMessage)
                };
            }

            var result = await SendMailToBeSentAsync(mailToBeSent);
            if (result.Succeeded)
            {
                return new BaseMutationResponse { IsSuccess = true };
            }

            // The code tells the caller why, so a configuration error can be fixed without a log
            // search; it is a constant, so nothing from an exception, a reply or an address leaks.
            // The ItemId is still the key to the log lines with the detail.
            return new BaseMutationResponse
            {
                IsSuccess = false,
                Errors = new Dictionary<string, string>
                {
                    { "Send", $"The mail was not sent ({result.FailureCode}). Mail id: {mailToBeSent.ItemId}" },
                    { "Code", result.FailureCode! }
                }
            };
        }

        public async Task<MailToBeSent> MapAsync(BaseMailRequest request, string organizationId, bool onlyUser = true, bool isTestMail = false)
        {
            if (BlocksContext.GetContext() is null)
            {
                _logger.LogError(
                    "MAIL MAPPING: no BlocksContext on this thread, so the tenant is unknown and the template lookup cannot run. purpose={Purpose}",
                    request.Purpose);
            }

            var toUsers = request.To;
            var ccUsers = request.Cc;
            var bccUsers = request.Bcc;

            if (onlyUser)
            {
                toUsers = await _mailRepository.GetRecipientsOfUsers(request.To);
                ccUsers = await _mailRepository.GetRecipientsOfUsers(request.Cc);
                bccUsers = await _mailRepository.GetRecipientsOfUsers(request.Bcc);

                // This lookup drops anything that is not a registered user and reports nothing, so
                // a mail can reach fewer people than asked for and look entirely successful.
                WarnIfRecipientsDropped("To", request.To, toUsers);
                WarnIfRecipientsDropped("Cc", request.Cc, ccUsers);
                WarnIfRecipientsDropped("Bcc", request.Bcc, bccUsers);
            }

            var (templateChoice, language, languageSource) = await FindTemplateAsync(request.Purpose, request.Language, organizationId, request.CorrelationId);
            if (templateChoice.TiedTemplateIds.Count > 1)
            {
                // Nothing makes Name + Language unique within an organization; the pick is deterministic. Ids and
                // organizations only: the purpose and language are on the MAIL REQUESTED line.
                _logger.LogWarning(
                    "MAIL MAPPING: {Count} templates share the purpose and language in organization {TemplateOrganizationId}; using the lowest ItemId {TemplateId}. templateIds={TemplateIds} organizationId={OrganizationId}",
                    templateChoice.TiedTemplateIds.Count,
                    MailLog.SingleLine(MailOrganization.Normalize(templateChoice.Template!.OrganizationId)),
                    MailLog.SingleLine(templateChoice.Template.ItemId),
                    MailLog.SingleLine(string.Join(",", templateChoice.TiedTemplateIds)),
                    MailLog.SingleLine(organizationId));
            }

            return await CompleteMappingAsync(request, new Recipients(toUsers, ccUsers, bccUsers), templateChoice.Template, organizationId,
                request.Purpose, language, isTestMail, languageSource);
        }

        /// <summary>
        /// The template for the purpose, in the first language that has one: the requested language, then the project
        /// default language (IAM settings), then <see cref="FallbackLanguage"/>. No base-language matching: en-CH never
        /// matches an en-GB template. A blank requested language goes straight to the project default. The returned
        /// language is the one the template was found in; when none has one, the requested language (or, when blank, the
        /// last one tried), so the validator reports the purpose and language combination as missing.
        /// </summary>
        private async Task<(EmailTemplateChoice Choice, string? Language, string Source)> FindTemplateAsync(
            string? purpose, string? requestedLanguage, string organizationId, string? correlationId)
        {
            var requested = string.IsNullOrWhiteSpace(requestedLanguage) ? null : requestedLanguage.Trim();

            // Without a purpose there is nothing to look for in other languages; the validator reports the purpose.
            if (string.IsNullOrWhiteSpace(purpose))
            {
                return (await _mailRepository.GetEmailTemplateForOrganizationAsync(purpose, requestedLanguage, organizationId),
                    requestedLanguage, LanguageSources.None);
            }

            if (requested is not null)
            {
                var choice = await _mailRepository.GetEmailTemplateForOrganizationAsync(purpose, requested, organizationId);
                if (choice.Template is not null)
                {
                    return (choice, requested, LanguageSources.Requested);
                }
            }

            var tried = requested is null ? new List<string>() : new List<string> { requested };
            var projectDefault = await _mailRepository.GetProjectDefaultLanguageAsync();
            foreach (var (language, source) in new[] { (projectDefault, LanguageSources.ProjectDefault), (FallbackLanguage, LanguageSources.Fallback) })
            {
                if (string.IsNullOrWhiteSpace(language) || tried.Contains(language, StringComparer.Ordinal))
                {
                    continue;
                }

                tried.Add(language);
                var choice = await _mailRepository.GetEmailTemplateForOrganizationAsync(purpose, language, organizationId);
                if (choice.Template is not null)
                {
                    // The language values are on this line only, not on MAIL MAPPING (which carries no request value).
                    _logger.LogWarning(
                        "MAIL LANGUAGE FALLBACK: no {Purpose} template in {RequestedLanguage}; using the {LanguageSource} language {Language}. correlationId={CorrelationId}",
                        MailLog.SingleLine(purpose),
                        MailLog.SingleLine(requested ?? MailLog.None),
                        source,
                        MailLog.SingleLine(language),
                        MailLog.SingleLine(correlationId ?? MailLog.None));
                    return (choice, language, source);
                }
            }

            return (EmailTemplateChoice.None, requested ?? tried.LastOrDefault() ?? requestedLanguage, LanguageSources.None);
        }

        /// <summary>
        /// A test mail of one exact template: its own organization chooses the configuration, and its Purpose and
        /// Language are used. An unknown id keeps the request's Purpose (or the id itself) so the validator returns
        /// the existing "does not exist" message.
        /// </summary>
        private async Task<MailToBeSent> MapTestTemplateAsync(SendMailToAny request)
        {
            var template = await _mailRepository.GetEmailTemplateByIdAsync(request.TemplateId!);
            var organizationId = MailOrganization.Normalize(template?.OrganizationId);
            var purpose = template?.Name ?? (string.IsNullOrWhiteSpace(request.Purpose) ? request.TemplateId! : request.Purpose!);
            var language = template?.Language ?? request.Language;

            return await CompleteMappingAsync(request, new Recipients(request.To, request.Cc, request.Bcc), template, organizationId, purpose, language,
                isTestMail: true, LanguageSources.Template);
        }

        /// <summary>The resolved To, Cc and Bcc of one mail.</summary>
        private sealed record Recipients(IEnumerable<string> To, IEnumerable<string> Cc, IEnumerable<string> Bcc);

        private async Task<MailToBeSent> CompleteMappingAsync(BaseMailRequest request, Recipients recipients, EmailTemplate? template,
            string organizationId, string? purpose, string? language, bool isTestMail, string languageSource)
        {
            var configuration = template is null
                ? MailServerConfigurationChoice.None
                : await _mailRepository.GetMailServerConfigurationForSendAsync(template.MailConfigurationId, organizationId);

            if (configuration.TiedConfigurationIds.Count > 1)
            {
                // Only while two assignments of the organization race (C11); the next assignment settles it. Ids only.
                _logger.LogWarning(
                    "MAIL MAPPING: {Count} shared configurations list organization {OrganizationId}; using the lowest ItemId {ConfigurationId}. configurationIds={ConfigurationIds}",
                    configuration.TiedConfigurationIds.Count,
                    MailLog.SingleLine(organizationId),
                    MailLog.SingleLine(configuration.Configuration!.ItemId),
                    MailLog.SingleLine(string.Join(",", configuration.TiedConfigurationIds)));
            }

            // H11 fields and ids only, each on one line: no request value (purpose, language and recipients are on the
            // MAIL REQUESTED and MAIL REJECTED lines, which carry the correlation id and this mailId).
            var mailId = Guid.NewGuid().ToString();
            var organizationField = MailLog.SingleLine(organizationId);
            var templateOrganizationField = template is null ? MailLog.None : MailLog.SingleLine(MailOrganization.Normalize(template.OrganizationId));

            if (template is null)
            {
                _logger.LogError(
                    "MAIL MAPPING: no EmailTemplate. mailId={MailId} organizationId={OrganizationId} templateOrganizationId={TemplateOrganizationId} configurationSource={ConfigurationSource} languageSource={LanguageSource}. Check the EmailTemplates collection: no template in the requested language, the project default language or the fallback language.",
                    mailId, organizationField, templateOrganizationField, configuration.SourceName, languageSource);
            }
            else if (configuration.Configuration is null)
            {
                _logger.LogError(
                    "MAIL MAPPING: no MailServerConfiguration. mailId={MailId} organizationId={OrganizationId} templateId={TemplateId} templateOrganizationId={TemplateOrganizationId} configurationSource={ConfigurationSource} languageSource={LanguageSource}. Check the template's MailConfigurationId, the organization default and the project default in the MailServerConfiguration collection; inbound configurations are never used.",
                    mailId, organizationField, MailLog.SingleLine(template.ItemId), templateOrganizationField, configuration.SourceName, languageSource);
            }
            else
            {
                _logger.LogInformation(
                    "MAIL MAPPING: mailId={MailId} organizationId={OrganizationId} templateId={TemplateId} templateOrganizationId={TemplateOrganizationId} configurationId={ConfigurationId} configurationSource={ConfigurationSource} languageSource={LanguageSource}",
                    mailId, organizationField, MailLog.SingleLine(template.ItemId), templateOrganizationField,
                    MailLog.SingleLine(configuration.Configuration.ItemId), configuration.SourceName, languageSource);
            }

            return new MailToBeSent
            {
                ItemId = mailId,
                To = recipients.To,
                Cc = recipients.Cc,
                Bcc = recipients.Bcc,

                BodyDataContext = request.BodyDataContext,
                // The language the template was found in (see FindTemplateAsync). A missing purpose, or a missing
                // language with no purpose, stays null for EmailValidator to report.
                Name = purpose!,
                Language = language!,
                Attachments = request.Attachments ?? Enumerable.Empty<string>(),// new string[] { },
                ReplyTo = request.ReplyTo,
                SubjectDataContext = request.SubjectDataContext,
                EmailTemplate = template!,
                MailServerConfiguration = configuration.Configuration!,
                IsTestMail = isTestMail,
                CorrelationId = request.CorrelationId
            };
        }

        private void WarnIfRecipientsDropped(string field, IEnumerable<string>? requested, IEnumerable<string>? resolved)
        {
            var asked = MailLog.Count(requested);
            var found = MailLog.Count(resolved);

            if (asked == found)
            {
                return;
            }

            _logger.LogWarning(
                "MAIL MAPPING: {Dropped} of {Asked} {Field} recipient(s) are not registered users and were dropped. requested={Requested}",
                asked - found, asked, field, MailLog.Recipients(requested));
        }

        private async Task<MailSendResult> SendMailToBeSentAsync(MailToBeSent mailToBeSent)
        {
            // "MAIL PERSISTED" now means "accepted for sending"; the mail is no longer stored.
            _logger.LogInformation(
                "MAIL PERSISTED: itemId={ItemId} purpose={Purpose} to={To} attachments={AttachmentCount} correlationId={CorrelationId}",
                mailToBeSent.ItemId,
                MailLog.SingleLine(mailToBeSent.Name),
                MailLog.SingleLine(MailLog.Recipients(mailToBeSent.To)),
                MailLog.Count(mailToBeSent.Attachments),
                MailLog.SingleLine(mailToBeSent.CorrelationId));

            return await _sendMailService.ProcessSendMailAsync(mailToBeSent);
        }

        public async Task SendToQueueAsync<T>(string queue, T payload) where T : class
        {
            await _messageClient.SendToConsumerAsync(new ConsumerMessage<T>
            {
                ConsumerName = queue,
                Payload = payload
            });
        }

        public async Task<GetMailBoxMailsResponse> GetMailBoxMailsAsync(GetMailBoxMails request)
        {

            if (!string.IsNullOrEmpty(request.Status) &&
                (!Enum.TryParse<MailStatus>(request.Status, true, out var status) ||
                 !CommunicationConstants.AllowedFilterStatuses.Contains(status)))
            {
                var allowed = string.Join(", ", CommunicationConstants.AllowedFilterStatuses);
                return new GetMailBoxMailsResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                     {
                         { "Status", $"Invalid status: {request.Status}. Allowed values are: {allowed}" }
                     }
                };
            }

            var (mails, count) = await _mailRepository.GetMailBoxAggregatedMails(request);
            return new GetMailBoxMailsResponse
            {
                IsSuccess = true,
                Mails = mails,
                TotalCount = count
            };
        }

        public async Task<GetMailBoxMailResponse> GetMailBoxMailAsync(GetMailBoxMail request)
        {
            var mail = await _mailRepository.GetMailBoxMail(request.MessageId, BlocksContext.GetContext()?.TenantId);
            if (mail == null)
            {
                return new GetMailBoxMailResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string> { { "MessageId", "Mail not found" } }
                };
            }
            return new GetMailBoxMailResponse
            {
                IsSuccess = true,
                Mail = mail
            };
        }

        public Task<List<MailServerConfigurationSummary>> GetMailServerConfigurationSummariesAsync()
        {
            return _mailRepository.GetMailServerConfigurationSummariesAsync();
        }
    }
}
