using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>An open SSE answer of the service; dispose it to close the stream.</summary>
    public sealed class FunctionsServiceStream(HttpResponseMessage response, Stream body) : IAsyncDisposable
    {
        public Stream Body { get; } = body;

        public async ValueTask DisposeAsync()
        {
            await Body.DisposeAsync();
            response.Dispose();
        }
    }

    /// <summary>
    /// Calls to the blocks-functions service API (service-api.yaml) with an OS-signed JWT. A 4xx answer keeps its
    /// status and code (e.g. 409 FN_NO_PREVIOUS_VERSION); a 5xx or no answer is a 503 FN_SERVICE_ERROR.
    /// </summary>
    public interface IFunctionsServiceClient
    {
        Task<JsonElement?> SendAsync(HttpMethod method, string path, object? body, string? subject, CancellationToken cancellationToken = default);

        /// <summary>Same as the other overload with its own time limit (the scans take longer than a control call).</summary>
        Task<JsonElement?> SendAsync(HttpMethod method, string path, object? body, string? subject, TimeSpan timeout, CancellationToken cancellationToken = default);
        Task<FunctionsServiceStream> OpenStreamAsync(string path, string? subject, CancellationToken cancellationToken = default);

        /// <summary>A GET whose answer is read as text, byte for byte (a lockfile is hashed, so it must not be parsed and written again).</summary>
        Task<string> GetTextAsync(string path, string? subject, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionsServiceClient"/>
    public sealed class FunctionsServiceClient : IFunctionsServiceClient
    {
        public const string HttpClientName = "FunctionAppService";
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly IHttpClientFactory _http;
        private readonly IOsServiceTokenIssuer _tokens;
        private readonly FunctionAppOptions.ServiceOptions _options;
        private readonly ILogger<FunctionsServiceClient> _logger;

        public FunctionsServiceClient(IHttpClientFactory http, IOsServiceTokenIssuer tokens, IOptions<FunctionAppOptions> options, ILogger<FunctionsServiceClient> logger)
        {
            _http = http;
            _tokens = tokens;
            _options = options.Value.Service;
            _logger = logger;
        }

        public Task<JsonElement?> SendAsync(HttpMethod method, string path, object? body, string? subject, CancellationToken cancellationToken = default)
            => SendAsync(method, path, body, subject, TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 120)), cancellationToken);

        public async Task<JsonElement?> SendAsync(HttpMethod method, string path, object? body, string? subject, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            using var request = Request(method, path, subject);
            if (body is not null) request.Content = JsonContent.Create(body, options: Json);
            using var response = await CallAsync(request, HttpCompletionOption.ResponseContentRead, limit.Token, cancellationToken);
            await ThrowOnErrorAsync(response, path, limit.Token);
            if (response.Content.Headers.ContentLength == 0 || response.StatusCode == System.Net.HttpStatusCode.NoContent) return null;
            var text = await response.Content.ReadAsStringAsync(limit.Token);
            return string.IsNullOrWhiteSpace(text) ? null : JsonDocument.Parse(text).RootElement.Clone();
        }

        public async Task<string> GetTextAsync(string path, string? subject, CancellationToken cancellationToken = default)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 120)));
            using var request = Request(HttpMethod.Get, path, subject);
            using var response = await CallAsync(request, HttpCompletionOption.ResponseContentRead, limit.Token, cancellationToken);
            await ThrowOnErrorAsync(response, path, limit.Token);
            return await response.Content.ReadAsStringAsync(limit.Token);
        }

        public async Task<FunctionsServiceStream> OpenStreamAsync(string path, string? subject, CancellationToken cancellationToken = default)
        {
            var request = Request(HttpMethod.Get, path, subject);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            var response = await CallAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken, cancellationToken);
            try
            {
                await ThrowOnErrorAsync(response, path, cancellationToken);
                return new FunctionsServiceStream(response, await response.Content.ReadAsStreamAsync(cancellationToken));
            }
            catch
            {
                response.Dispose();
                throw;
            }
            finally
            {
                request.Dispose();
            }
        }

        private HttpRequestMessage Request(HttpMethod method, string path, string? subject)
        {
            if (string.IsNullOrWhiteSpace(_options.BaseUrl)) throw FunctionAppException.Unavailable("The function app service is not configured.");
            var request = new HttpRequestMessage(method, new Uri(_options.BaseUrl.TrimEnd('/') + path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.Issue(subject));
            return request;
        }

        private async Task<HttpResponseMessage> CallAsync(HttpRequestMessage request, HttpCompletionOption completion, CancellationToken token, CancellationToken caller)
        {
            try
            {
                return await _http.CreateClient(HttpClientName).SendAsync(request, completion, token);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !caller.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "The function app service did not answer {Method} {Path}", request.Method, request.RequestUri?.AbsolutePath);
                throw new FunctionAppException(503, FunctionAppCodes.ServiceError, "The function app service cannot be reached; try again shortly.");
            }
        }

        private async Task ThrowOnErrorAsync(HttpResponseMessage response, string path, CancellationToken cancellationToken)
        {
            if (response.IsSuccessStatusCode) return;
            var status = (int)response.StatusCode;
            var (code, message) = await ErrorOfAsync(response, cancellationToken);
            if (status is >= 400 and < 500 && status != 401)
                throw new FunctionAppException(status, code ?? FunctionAppCodes.ServiceError, message ?? "The function app service refused the call.");
            _logger.LogWarning("The function app service answered {Status} ({Code}) to {Path}", status, code, path);
            throw new FunctionAppException(503, FunctionAppCodes.ServiceError, "The function app service failed; try again shortly.");
        }

        private static async Task<(string? Code, string? Message)> ErrorOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            try
            {
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                var root = document.RootElement;
                return (Text(root, "code"), Text(root, "message"));
            }
            catch (JsonException)
            {
                return (null, null);
            }
        }

        private static string? Text(JsonElement element, string name)
            => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
