namespace Mail.DomainService.Ses
{
    /// <summary>
    /// An Amazon SNS HTTP(S) message as posted to <c>/logic/SesEvents/Receive</c>, with every field SNS signs.
    /// <see cref="SnsMessage"/> (the old MailBoxSyncService entity) carries only the fields it processed; this type adds
    /// the ones <see cref="ISnsMessageValidator"/> needs to check the signature.
    /// </summary>
    public sealed class SnsEnvelope
    {
        public string? Type { get; set; }
        public string? MessageId { get; set; }
        public string? Token { get; set; }
        public string? TopicArn { get; set; }
        public string? Subject { get; set; }
        public string? Message { get; set; }
        public string? Timestamp { get; set; }
        public string? SignatureVersion { get; set; }
        public string? Signature { get; set; }
        public string? SigningCertURL { get; set; }
        public string? SubscribeURL { get; set; }
        public string? UnsubscribeURL { get; set; }
    }

    /// <summary>The SNS message types the receiver knows (the signed ones).</summary>
    public static class SnsMessageTypes
    {
        public const string SubscriptionConfirmation = "SubscriptionConfirmation";
        public const string UnsubscribeConfirmation = "UnsubscribeConfirmation";
        public const string Notification = "Notification";
    }
}
