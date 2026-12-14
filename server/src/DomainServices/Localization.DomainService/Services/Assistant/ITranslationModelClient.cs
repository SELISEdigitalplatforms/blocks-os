using Newtonsoft.Json.Linq;
using System.Net;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// One chat-completion request to the translation model. <see cref="AssistantService"/> sends every AI request
    /// through this interface; <see cref="AzureOpenAiTranslationModelClient"/> is the implementation it creates when
    /// none is given, so another model service only needs another implementation.
    /// </summary>
    public interface ITranslationModelClient
    {
        /// <summary>
        /// Sends <paramref name="messages"/> once. Failures are returned, never thrown, except the cancellation of
        /// <paramref name="cancellationToken"/>, which propagates. With <paramref name="jsonSchema"/> null the request
        /// asks for plain text, as the single-item path always has.
        /// </summary>
        Task<ModelCompletion> CompleteAsync(IReadOnlyList<ModelMessage> messages, double temperature, ModelJsonSchema? jsonSchema,
            CancellationToken cancellationToken);
    }

    /// <summary>One chat message: <c>system</c> or <c>user</c>.</summary>
    public sealed record ModelMessage(string Role, string Content)
    {
        public const string SystemRole = "system";
        public const string UserRole = "user";
    }

    /// <summary>A strict JSON schema the answer must follow (structured outputs).</summary>
    public sealed record ModelJsonSchema(string Name, JObject Schema);

    /// <summary>How a request failed.</summary>
    public enum ModelFailure
    {
        /// <summary>408, 429, 5xx or a network error: may be retried.</summary>
        Retryable,

        /// <summary>Any other error status or a configuration error: a repeat gets the same answer.</summary>
        NonRetryable,

        /// <summary>
        /// The content filter stopped it: a 200 whose first choice finished with <c>content_filter</c>, or an HTTP 400
        /// whose <c>error.code</c> is <c>content_filter</c>.
        /// </summary>
        ContentFiltered
    }

    /// <summary>
    /// The outcome of one request. Without <see cref="Failure"/> the model answered (HTTP 200): <see cref="Text"/> is its
    /// content, or null when the answer had none (null content, a refusal, an unreadable body).
    /// </summary>
    public sealed class ModelCompletion
    {
        public string? Text { get; init; }
        public string? FinishReason { get; init; }
        /// <summary>Token counts from the answer's <c>usage</c>; returned only, never stored, logged or shown.</summary>
        public int? PromptTokens { get; init; }
        public int? CompletionTokens { get; init; }
        public ModelFailure? Failure { get; init; }
        /// <summary>The error body's <c>error.code</c> as a safe log code (<c>none</c> when absent).</summary>
        public string? ErrorCode { get; init; }
        /// <summary>The answer was HTTP 429.</summary>
        public bool Throttled { get; init; }
        /// <summary>How long the service asked to wait (429 Retry-After); null when it did not say.</summary>
        public TimeSpan? RetryAfter { get; init; }
        /// <summary>The HTTP status of the answer; null when no answer came (an exception or a configuration error).</summary>
        public HttpStatusCode? StatusCode { get; init; }
        /// <summary>The exception that ended the request, for the caller's log; null when an answer came.</summary>
        public Exception? Error { get; init; }
    }
}
