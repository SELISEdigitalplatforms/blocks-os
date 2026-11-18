namespace Mail.DomainService.Ses
{
    /// <summary>What the SES receiver did with one SNS post.</summary>
    public enum SnsProcessResult
    {
        /// <summary>A genuine message, handled (subscription confirmed, or the mail status recorded).</summary>
        Processed,

        /// <summary>Nothing to do (empty body, no type, an unknown type, no tenant header): answered 200 as before.</summary>
        Ignored,

        /// <summary>Not a genuine SNS message (signature or URLs refused): answered 400, nothing fetched or written.</summary>
        Rejected,

        /// <summary>A refusal could not be decided (the signing certificate could not be fetched): answered 503 so SNS retries; nothing written.</summary>
        Unavailable,
    }

    /// <summary>Handles one Amazon SNS post carrying SES mail events (old MailBoxSyncService, now in the Api's logic area).</summary>
    public interface ISnsEventProcessor
    {
        Task<SnsProcessResult> ProcessAsync(string body, CancellationToken cancellationToken = default);
    }
}
