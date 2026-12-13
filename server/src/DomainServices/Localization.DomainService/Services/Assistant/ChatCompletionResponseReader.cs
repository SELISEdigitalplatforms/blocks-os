using Newtonsoft.Json;
using System.Net;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// How a chat-completions answer becomes a <see cref="ModelCompletion"/>. Shared by
    /// <see cref="AzureOpenAiTranslationModelClient"/> and <see cref="BlocksAgentsTranslationModelClient"/>, so both
    /// clients give the same failure class, status, error code and Retry-After for the same answer.
    /// </summary>
    public static class ChatCompletionResponseReader
    {
        public const string ContentFilterCode = "content_filter";

        /// <summary>HTTP statuses retried as transient; any other non-200 status is final.</summary>
        private static readonly HashSet<HttpStatusCode> _retryableStatuses = new()
        {
            HttpStatusCode.RequestTimeout,
            HttpStatusCode.TooManyRequests,
            HttpStatusCode.InternalServerError,
            HttpStatusCode.BadGateway,
            HttpStatusCode.ServiceUnavailable,
            HttpStatusCode.GatewayTimeout
        };

        /// <summary>
        /// One answer: a 200 is read by <see cref="ReadContent"/>; 408, 429 and 5xx are retryable (a 429 also throttled,
        /// with its Retry-After); a 400 whose <c>error.code</c> is <c>content_filter</c> is content filtered; any other
        /// status is final with only its safe <c>error.code</c>.
        /// </summary>
        public static ModelCompletion Classify(HttpStatusCode status, string? body, TimeSpan? retryAfter)
        {
            if (status == HttpStatusCode.OK)
                return ReadContent(body);

            var throttled = status == HttpStatusCode.TooManyRequests;
            if (_retryableStatuses.Contains(status))
            {
                return new ModelCompletion
                {
                    Failure = ModelFailure.Retryable,
                    StatusCode = status,
                    Throttled = throttled,
                    RetryAfter = throttled ? retryAfter : null
                };
            }

            var errorCode = AssistantService.ReadErrorCode(body);
            return new ModelCompletion
            {
                Failure = status == HttpStatusCode.BadRequest && errorCode == ContentFilterCode ? ModelFailure.ContentFiltered : ModelFailure.NonRetryable,
                StatusCode = status,
                ErrorCode = errorCode
            };
        }

        /// <summary>
        /// A 200: the first choice's content and finish reason. A <c>content_filter</c> finish is
        /// <see cref="ModelFailure.ContentFiltered"/>; no content (null, a refusal or an unreadable body) is a null text.
        /// </summary>
        public static ModelCompletion ReadContent(string? body)
        {
            ChatGptAiCompletionRequestResponse? response = null;
            try
            {
                response = string.IsNullOrWhiteSpace(body) ? null : JsonConvert.DeserializeObject<ChatGptAiCompletionRequestResponse>(body);
            }
            catch (JsonException)
            {
                // Unreadable body: handled below as "no content".
            }

            var choice = response?.choices?.FirstOrDefault();
            var finishReason = choice?.finish_reason;
            var filtered = string.Equals(finishReason, ContentFilterCode, StringComparison.OrdinalIgnoreCase);
            return new ModelCompletion
            {
                Text = filtered ? null : choice?.message?.content,
                FinishReason = finishReason,
                PromptTokens = response?.usage?.prompt_tokens,
                CompletionTokens = response?.usage?.completion_tokens,
                Failure = filtered ? ModelFailure.ContentFiltered : null,
                StatusCode = HttpStatusCode.OK
            };
        }

        /// <summary>
        /// A request that ended with an exception instead of an answer: network failures (and an HttpClient timeout)
        /// are retryable; configuration errors and an open circuit are not.
        /// </summary>
        public static ModelCompletion FromException(Exception error) =>
            new() { Failure = IsRetryable(error) ? ModelFailure.Retryable : ModelFailure.NonRetryable, Error = error };

        /// <summary>Network failures (and an HttpClient timeout) are transient; anything else is not.</summary>
        public static bool IsRetryable(Exception error) =>
            error is HttpRequestException or IOException or OperationCanceledException;
    }
}
