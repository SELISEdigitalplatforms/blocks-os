using Blocks.Genesis;

namespace Localization.DomainService.Services
{
    public class AiCompletionRequest
    {
        public string Message { get; set; }
        public double Temperature { get; set; }
        public CancellationToken CancellationToken { get; set; }

        /// <summary>Set by AiCompletion on a 429: how long Azure asked to wait before the retry.</summary>
        public TimeSpan? RetryAfter { get; set; }

        /// <summary>
        /// Set by AiCompletion when it returns null: whether the failure may be retried. Null (not set, for example by a
        /// test override) is treated as <see cref="AiCallFailure.Retryable"/>.
        /// </summary>
        public AiCallFailure? Failure { get; set; }

        public AiCompletionRequest(string message, double temperature) 
        { 
            Message = message;
            Temperature = temperature;
        }
    }
}
