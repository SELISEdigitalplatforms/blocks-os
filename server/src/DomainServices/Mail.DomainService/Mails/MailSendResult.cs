namespace Mail.DomainService.Mails
{
    /// <summary>
    /// The outcome of one send attempt: success, or the <see cref="MailFailureCode"/> that says why
    /// it failed.
    /// </summary>
    /// <remarks>
    /// Built only through <see cref="Success"/> and <see cref="Failed"/>, so a success never has a
    /// code and a failure always has one.
    /// </remarks>
    public sealed record MailSendResult
    {
        private static readonly MailSendResult _success = new(true, null, false);

        private MailSendResult(bool succeeded, string? failureCode, bool isSmtpTransportFailure)
        {
            Succeeded = succeeded;
            FailureCode = failureCode;
            IsSmtpTransportFailure = isSmtpTransportFailure;
        }

        public bool Succeeded { get; }

        /// <summary>A <see cref="MailFailureCode"/> value; null exactly when the send succeeded.</summary>
        public string? FailureCode { get; }

        /// <summary>
        /// True when an SMTP client failed after it was handed the composed message. Those failures
        /// keep the status event's long-standing SMTP text; every other failure names its code there.
        /// </summary>
        public bool IsSmtpTransportFailure { get; }

        public static MailSendResult Success() => _success;

        /// <param name="code">A <see cref="MailFailureCode"/> value.</param>
        /// <param name="smtpTransport">
        /// True only from an SMTP client, for a failure after it was handed the composed message.
        /// </param>
        public static MailSendResult Failed(string code, bool smtpTransport = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(code);
            return new MailSendResult(false, code, smtpTransport);
        }
    }
}
