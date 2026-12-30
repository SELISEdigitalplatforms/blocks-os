namespace Mail.DomainService.Mails.Office365
{
    /// <summary>
    /// The classified reason an Office 365 send failed, by its long-standing member names.
    /// </summary>
    /// <remarks>
    /// Each value is defined once, in <see cref="MailFailureCode"/>. An outbound send returns the
    /// code to its caller and carries it on the status event, besides writing it to the log
    /// (<see cref="Office365FailureLog"/>). That is safe because every code is a constant: none of
    /// them is derived from, or carries, a secret, a token, a recipient or a raw provider response.
    /// The codes the inbound poller writes (vault, secret and token failures) stay log-only: inbound
    /// polling has no caller to return them to.
    /// </remarks>
    public static class Office365FailureCode
    {
        /// <summary>Runtime configuration or context validation failed.</summary>
        public const string ConfigInvalid = MailFailureCode.O365ConfigInvalid;

        /// <summary>The secret is missing, denied, locked or deleted.</summary>
        public const string SecretResolutionFailed = MailFailureCode.O365SecretResolutionFailed;

        /// <summary>
        /// The secret store could not be reached.
        /// </summary>
        /// <remarks>
        /// Separate from <see cref="SecretResolutionFailed"/> on purpose. The two need opposite
        /// responses — a missing or denied secret is a broken configuration that will never
        /// succeed, an unreachable store is transient — and an operator should not have to read an
        /// exception type to tell them apart.
        /// </remarks>
        public const string VaultUnavailable = MailFailureCode.O365VaultUnavailable;

        /// <summary>The Azure credential or token request failed.</summary>
        public const string TokenAcquisitionFailed = MailFailureCode.O365TokenAcquisitionFailed;

        /// <summary>TLS negotiation, certificate validation or transport setup failed.</summary>
        public const string TlsFailed = MailFailureCode.O365TlsFailed;

        /// <summary>
        /// The credential was refused: SMTP password authentication, or a Graph 401 for the token.
        /// </summary>
        public const string AuthenticationFailed = MailFailureCode.O365AuthenticationFailed;

        /// <summary>
        /// Graph accepted the token but the application may not do this with the mailbox.
        /// </summary>
        /// <remarks>
        /// <c>Mail.Send</c> not granted or not consented, an application access policy that
        /// excludes the mailbox, or — for a message too large to send in one request —
        /// <c>Mail.ReadWrite</c> missing for the draft it has to be built in. Inbound, it means
        /// <c>Mail.Read</c> is not granted or the access policy excludes the mailbox.
        /// </remarks>
        public const string PermissionDenied = MailFailureCode.O365PermissionDenied;

        /// <summary>The configured mailbox does not exist, or has no Exchange Online mailbox.</summary>
        public const string MailboxNotFound = MailFailureCode.O365MailboxNotFound;

        /// <summary>Exchange refused the configured From identity.</summary>
        public const string SendAsDenied = MailFailureCode.O365SendAsDenied;

        /// <summary>Exchange returned a throttling or transient rate response.</summary>
        public const string Throttled = MailFailureCode.O365Throttled;

        /// <summary>Exchange rejected one or more recipients.</summary>
        public const string RecipientRejected = MailFailureCode.O365RecipientRejected;

        /// <summary>The message is over the mailbox's or the organization's size limit.</summary>
        public const string MessageTooLarge = MailFailureCode.O365MessageTooLarge;

        /// <summary>Any other SMTP or session failure.</summary>
        public const string SmtpFailed = MailFailureCode.O365SmtpFailed;

        /// <summary>Any other Graph failure, including a request that never got a response.</summary>
        public const string GraphFailed = MailFailureCode.O365GraphFailed;
    }
}
