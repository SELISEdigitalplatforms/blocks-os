namespace Localization.DomainService.Services
{
    /// <summary>How a failed Azure OpenAI call is handled: retried after the failure delay, or final.</summary>
    public enum AiCallFailure
    {
        /// <summary>A transient outcome (408, 429, 5xx, a network error, the per-call timeout): retried while calls are left.</summary>
        Retryable,

        /// <summary>An answer that cannot change on a repeat (other 4xx, content filter, no content, configuration errors): not retried.</summary>
        NonRetryable
    }
}
