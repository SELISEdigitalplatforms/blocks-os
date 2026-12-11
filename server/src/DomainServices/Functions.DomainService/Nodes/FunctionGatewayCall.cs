using System.Diagnostics;
using System.Globalization;
using System.Text;
using Workflow.DomainService.Nodes.ActionHttpRequestV1;

namespace Functions.DomainService.Nodes
{
    /// <summary>
    /// One call to send: the URL, method, extra headers, JSON body (or none), the user token (or none), the project key and
    /// the step's wait time. <paramref name="IdempotencyKey"/> (<c>executionId:nodeId:itemIndex</c>) goes as the
    /// <c>Idempotency-Key</c> header on every try, so a function can tell a retry from a new call.
    /// </summary>
    public sealed record FunctionCallRequest(
        Uri Url, string Method, IReadOnlyDictionary<string, string> Headers, string? JsonBody, string? BearerToken, string ProjectKey, int TimeoutSeconds,
        string? IdempotencyKey = null, EventHop? Hop = null);

    /// <summary>
    /// The send depth a workflow run carries from the function that started it, signed with the sender key
    /// (<see cref="Functions.DomainService.TenantApp.Actions.IFunctionSenderSigner"/>); the pod accepts it only with a valid signature.
    /// </summary>
    public sealed record EventHop(int Hop, string Signature)
    {
        /// <summary>Genesis baggage key the blocks-functions service sets on a <c>fn.*</c> action.</summary>
        public const string BaggageKey = "fn.hop";
        public const string Header = "x-fn-event-hop";
        public const string SignatureHeader = "x-fn-event-hop-sig";
        public const int Max = 100;
    }

    /// <summary>The function did not answer within the step's wait time.</summary>
    public sealed class FunctionCallTimeoutException(int seconds) : Exception(FunctionCallResponse.Timeout(seconds));

    /// <summary>
    /// Sends one function call to the Gateway. <c>x-blocks-key</c> is always <see cref="FunctionCallRequest.ProjectKey"/>
    /// (the workflow's project) and <c>Authorization</c> only the run's user token: both are set here, after the step's
    /// own headers, so a step can never replace them. The token is never logged.
    /// <see cref="SendWithRetriesAsync"/> adds the retries: at most <see cref="MaxTries"/> tries on 429 / 502 / 503 / a waking
    /// function, never on another answer, and all of them inside the step's wait time.
    /// </summary>
    public static class FunctionGatewayCall
    {
        public const string HttpClientName = "FunctionAppGateway";
        public const string IdempotencyKeyHeader = "Idempotency-Key";
        public const int MaxTries = 3;
        private const string RetryAfterHeader = "retry-after";
        private const int FirstBackoffSeconds = 1;

        /// <summary>The key for one call: the run, the node and the input item. The same on every try of that call.</summary>
        public static string IdempotencyKeyOf(string executionId, string nodeId, int itemIndex)
            => string.Create(CultureInfo.InvariantCulture, $"{executionId}:{nodeId}:{itemIndex}");

        public static Task<FunctionCallAnswer> SendAsync(HttpClient client, FunctionCallRequest call, CancellationToken cancellationToken)
            => SendAsync(client, call, WorkflowOutboundGuard.MaxResponseBytes, cancellationToken);

        /// <summary>Like <see cref="SendAsync(HttpClient, FunctionCallRequest, CancellationToken)"/> with its own answer size cap.</summary>
        public static Task<FunctionCallAnswer> SendAsync(HttpClient client, FunctionCallRequest call, long maxResponseBytes, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(call);
            return SendOnceAsync(client, call, TimeSpan.FromSeconds(call.TimeoutSeconds), maxResponseBytes, cancellationToken);
        }

        /// <summary>
        /// Sends the call and tries again on a short outage: 429, 502, 503 and 504 only from a waking function, at most
        /// <see cref="MaxTries"/> tries. The wait is the answer's <c>Retry-After</c>, else 1 s, 2 s, 4 s. The step's wait time
        /// covers every try and every pause: a try gets what is left of it, and no retry starts when the pause alone would use it up.
        /// When the answer is 401 <c>FN_ACCESS_CHANGED</c> for a call that carries a user token, <paramref name="refreshToken"/>
        /// gets a fresh token and the call goes once more with it (this one extra try does not count against the three);
        /// no fresh token (null) returns the 401. Any other answer, and a timeout, return at once.
        /// </summary>
        /// <param name="delay">The pause between tries (tests pass a recorder); <see cref="Task.Delay(TimeSpan, CancellationToken)"/> by default.</param>
        public static async Task<FunctionCallAnswer> SendWithRetriesAsync(HttpClient client, FunctionCallRequest call, long maxResponseBytes,
            Func<CancellationToken, Task<string?>>? refreshToken, Func<TimeSpan, CancellationToken, Task>? delay, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(call);
            delay ??= (time, token) => Task.Delay(time, token);
            var budget = TimeSpan.FromSeconds(call.TimeoutSeconds);
            var spent = TimeSpan.Zero;
            var current = call;
            var refreshed = false;
            var tries = 0;
            while (true)
            {
                var started = Stopwatch.GetTimestamp();
                var answer = await SendOnceAsync(client, current, budget - spent, maxResponseBytes, cancellationToken);
                spent += Stopwatch.GetElapsedTime(started);

                if (!refreshed && refreshToken is not null && current.BearerToken is not null && FunctionCallResponse.IsAccessChanged(answer) && spent < budget)
                {
                    refreshed = true;
                    var fresh = await refreshToken(cancellationToken);
                    if (string.IsNullOrWhiteSpace(fresh)) return answer;
                    current = current with { BearerToken = fresh };
                    continue;
                }

                tries++;
                if (tries >= MaxTries || !FunctionCallResponse.IsRetryable(answer)) return answer;
                var pause = PauseBefore(answer, tries);
                if (spent + pause >= budget) return answer;
                await delay(pause, cancellationToken);
                spent += pause;
            }
        }

        /// <summary>How long to wait before the next try: the answer's Retry-After (seconds or a date), else 1 s, 2 s, 4 s by the number of tries so far.</summary>
        internal static TimeSpan PauseBefore(FunctionCallAnswer answer, int triesSoFar)
        {
            if (answer.Headers.TryGetValue(RetryAfterHeader, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                if (int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) return TimeSpan.FromSeconds(seconds);
                if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                    return at > DateTimeOffset.UtcNow ? at - DateTimeOffset.UtcNow : TimeSpan.Zero;
            }
            return TimeSpan.FromSeconds(FirstBackoffSeconds << Math.Max(0, triesSoFar - 1));
        }

        private static async Task<FunctionCallAnswer> SendOnceAsync(HttpClient client, FunctionCallRequest call, TimeSpan wait, long maxResponseBytes, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(call);
            using var request = Build(call);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(wait);
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var body = await WorkflowHttpResponseReader.ReadAsStringCappedAsync(response.Content, maxResponseBytes, timeout.Token);
                return new FunctionCallAnswer((int)response.StatusCode, HeadersOf(response), body);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new FunctionCallTimeoutException(call.TimeoutSeconds);
            }
        }

        /// <summary>The request message. Exposed for tests: the Blocks headers must win over the step's headers.</summary>
        internal static HttpRequestMessage Build(FunctionCallRequest call)
        {
            var request = new HttpRequestMessage(new HttpMethod(call.Method), call.Url);
            string? contentType = null;
            foreach (var (name, value) in call.Headers)
            {
                if (string.Equals(name, FunctionCallRequestBuilder.ContentTypeHeader, StringComparison.OrdinalIgnoreCase)) contentType = value;
                else request.Headers.TryAddWithoutValidation(name, value);
            }
            if (call.JsonBody is not null)
            {
                request.Content = new StringContent(call.JsonBody, Encoding.UTF8);
                request.Content.Headers.Remove(FunctionCallRequestBuilder.ContentTypeHeader);
                request.Content.Headers.TryAddWithoutValidation(FunctionCallRequestBuilder.ContentTypeHeader, contentType ?? "application/json");
            }

            request.Headers.Remove(FunctionCallRequestBuilder.KeyHeader);
            request.Headers.Remove(FunctionCallRequestBuilder.AuthorizationHeader);
            request.Headers.Remove(IdempotencyKeyHeader);
            if (!string.IsNullOrWhiteSpace(call.IdempotencyKey))
                request.Headers.TryAddWithoutValidation(IdempotencyKeyHeader, call.IdempotencyKey);
            request.Headers.TryAddWithoutValidation(FunctionCallRequestBuilder.KeyHeader, call.ProjectKey);
            if (call.Hop is not null)
            {
                request.Headers.TryAddWithoutValidation(EventHop.Header, call.Hop.Hop.ToString(CultureInfo.InvariantCulture));
                request.Headers.TryAddWithoutValidation(EventHop.SignatureHeader, call.Hop.Signature);
            }
            if (!string.IsNullOrWhiteSpace(call.BearerToken))
                request.Headers.TryAddWithoutValidation(FunctionCallRequestBuilder.AuthorizationHeader, "Bearer " + call.BearerToken);
            return request;
        }

        private static Dictionary<string, string> HeadersOf(HttpResponseMessage response)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
                headers[name] = string.Join(", ", values);
            return headers;
        }
    }
}
