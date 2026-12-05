using System.Text;
using Workflow.DomainService.Nodes.ActionHttpRequestV1;

namespace Functions.DomainService.Nodes
{
    /// <summary>One call to send: the URL, method, extra headers, JSON body (or none), the user token (or none) and the project key.</summary>
    public sealed record FunctionCallRequest(
        Uri Url, string Method, IReadOnlyDictionary<string, string> Headers, string? JsonBody, string? BearerToken, string ProjectKey, int TimeoutSeconds);

    /// <summary>The function did not answer within the step's wait time.</summary>
    public sealed class FunctionCallTimeoutException(int seconds) : Exception(FunctionCallResponse.Timeout(seconds));

    /// <summary>
    /// Sends one function call to the Gateway. <c>x-blocks-key</c> is always <see cref="FunctionCallRequest.ProjectKey"/>
    /// (the workflow's project) and <c>Authorization</c> only the run's user token: both are set here, after the step's
    /// own headers, so a step can never replace them. The token is never logged.
    /// </summary>
    public static class FunctionGatewayCall
    {
        public const string HttpClientName = "FunctionAppGateway";

        public static Task<FunctionCallAnswer> SendAsync(HttpClient client, FunctionCallRequest call, CancellationToken cancellationToken)
            => SendAsync(client, call, WorkflowOutboundGuard.MaxResponseBytes, cancellationToken);

        /// <summary>Like <see cref="SendAsync(HttpClient, FunctionCallRequest, CancellationToken)"/> with its own answer size cap.</summary>
        public static async Task<FunctionCallAnswer> SendAsync(HttpClient client, FunctionCallRequest call, long maxResponseBytes, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(call);
            using var request = Build(call);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(call.TimeoutSeconds));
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
            request.Headers.TryAddWithoutValidation(FunctionCallRequestBuilder.KeyHeader, call.ProjectKey);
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
