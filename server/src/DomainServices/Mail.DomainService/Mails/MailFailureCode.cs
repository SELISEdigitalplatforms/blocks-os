namespace Mail.DomainService.Mails
{
    /// <summary>
    /// The one catalogue of reasons a mail send can fail, for every provider and every exit of the
    /// send pipeline.
    /// </summary>
    /// <remarks>
    /// A code is returned to the caller (the <c>Code</c> entry of the failed response and inside its
    /// <c>Send</c> text), carried on <c>MailSentEvent.FailureCode</c> and passed to the admin
    /// notification. That is safe because every value is a constant: none is built from an
    /// exception, an SMTP reply, a recipient, a client id, a secret or a secret reference, so
    /// nothing a caller sees can leak one. Values contain only <c>A-Z</c>, <c>0-9</c> and
    /// <c>_</c>, and they are a contract: consumers branch on them, so a value is never changed.
    /// </remarks>
    public static class MailFailureCode
    {
        // The send pipeline, whatever the provider.

        /// <summary>The mail reached the send step without its template or server configuration.</summary>
        public const string MappingIncomplete = "MAIL_MAPPING_INCOMPLETE";

        /// <summary>No outbound sender is registered for the configuration's provider.</summary>
        public const string ProviderNotRegistered = "MAIL_PROVIDER_NOT_REGISTERED";

        /// <summary>An attachment could not be resolved or downloaded from storage.</summary>
        public const string AttachmentFailed = "MAIL_ATTACHMENT_FAILED";

        /// <summary>The account password could not be read from Blocks Secrets.</summary>
        public const string CredentialFailed = "MAIL_CREDENTIAL_FAILED";

        /// <summary>The secret store holding the account password could not be reached.</summary>
        public const string VaultUnavailable = "MAIL_VAULT_UNAVAILABLE";

        /// <summary>The message could not be built, for example because an address could not be parsed.</summary>
        public const string MessageInvalid = "MAIL_MESSAGE_INVALID";

        /// <summary>The sender threw an exception that has no more specific code.</summary>
        public const string SendFailed = "MAIL_SEND_FAILED";

        /// <summary>A queued mail was rejected by validation before any send.</summary>
        public const string ValidationRejected = "MAIL_VALIDATION_REJECTED";

        // SMTP: Amazon SES, Zoho and Gmail, through MailKit or System.Net.Mail.

        /// <summary>The SMTP server could not be reached, or the connection broke while connecting.</summary>
        public const string SmtpConnectFailed = "SMTP_CONNECT_FAILED";

        /// <summary>TLS negotiation or certificate validation failed.</summary>
        public const string SmtpTlsFailed = "SMTP_TLS_FAILED";

        /// <summary>The SMTP server refused the account's credentials.</summary>
        public const string SmtpAuthenticationFailed = "SMTP_AUTHENTICATION_FAILED";

        /// <summary>The SMTP server refused one or more recipients.</summary>
        public const string SmtpRecipientRejected = "SMTP_RECIPIENT_REJECTED";

        /// <summary>The SMTP server refused the sender address.</summary>
        public const string SmtpSenderRejected = "SMTP_SENDER_REJECTED";

        /// <summary>The SMTP server answered with a rate-limit or temporary-capacity status.</summary>
        public const string SmtpThrottled = "SMTP_THROTTLED";

        /// <summary>Any other SMTP failure.</summary>
        public const string SmtpFailed = "SMTP_FAILED";

        // Office 365, over Microsoft Graph or Exchange Online SMTP. Values unchanged since they were
        // introduced as log-only codes; Office365FailureCode names the same values.

        /// <summary>Runtime configuration or context validation failed.</summary>
        public const string O365ConfigInvalid = "O365_CONFIG_INVALID";

        /// <summary>The client secret is missing, denied, locked or deleted.</summary>
        public const string O365SecretResolutionFailed = "O365_SECRET_RESOLUTION_FAILED";

        /// <summary>The secret store could not be reached.</summary>
        public const string O365VaultUnavailable = "O365_VAULT_UNAVAILABLE";

        /// <summary>The Azure credential or token request failed.</summary>
        public const string O365TokenAcquisitionFailed = "O365_TOKEN_ACQUISITION_FAILED";

        /// <summary>TLS negotiation, certificate validation or transport setup failed.</summary>
        public const string O365TlsFailed = "O365_TLS_FAILED";

        /// <summary>The credential was refused: SMTP password authentication, or a Graph 401 for the token.</summary>
        public const string O365AuthenticationFailed = "O365_AUTHENTICATION_FAILED";

        /// <summary>Graph accepted the token but the application may not do this with the mailbox.</summary>
        public const string O365PermissionDenied = "O365_PERMISSION_DENIED";

        /// <summary>The configured mailbox does not exist, or has no Exchange Online mailbox.</summary>
        public const string O365MailboxNotFound = "O365_MAILBOX_NOT_FOUND";

        /// <summary>Exchange refused the configured From identity.</summary>
        public const string O365SendAsDenied = "O365_SEND_AS_DENIED";

        /// <summary>Exchange returned a throttling or transient rate response.</summary>
        public const string O365Throttled = "O365_THROTTLED";

        /// <summary>Exchange rejected one or more recipients.</summary>
        public const string O365RecipientRejected = "O365_RECIPIENT_REJECTED";

        /// <summary>The message is over the mailbox's or the organization's size limit.</summary>
        public const string O365MessageTooLarge = "O365_MESSAGE_TOO_LARGE";

        /// <summary>Any other Office 365 SMTP or session failure.</summary>
        public const string O365SmtpFailed = "O365_SMTP_FAILED";

        /// <summary>Any other Graph failure, including a request that never got a response.</summary>
        public const string O365GraphFailed = "O365_GRAPH_FAILED";
    }
}
