using Blocks.Genesis;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Localization.DomainService.Services.HelperService
{
    public class HttpHelperServices : IHttpHelperServices
    {
        private readonly IHttpService _httpService;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<HttpHelperServices> _logger;
        private readonly HttpClient _httpClient;

        public HttpHelperServices(IHttpService httpService, IHttpClientFactory httpClientFactory, ILogger<HttpHelperServices> logger, HttpClient httpClient)
        {
            _httpService = httpService;
            _httpClientFactory = httpClientFactory;
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task<(T?, string)> MakeHttpGetRequest<T>(string url, string token = null, Dictionary<string, string> headers = null) where T : class
        {
            try
            {
                Console.WriteLine($"Making GET request to: {url}");
                var (data, rawResponse) = await _httpService.Get<T>(url, headers);
                return (data, rawResponse);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error making GET request to: {url}, Exception: {ex.Message}");
                return (null, "Operation Failed.");
            }
        }

        public async Task<(T?, string)> MakeHttpPostRequest<T>(object payload, string url, Dictionary<string, string> headers = null, string token = null, string contentType = "application/json") where T : class
        {
            try
            {
                var (data, rawResponse) = await _httpService.Post<T>(payload, url, contentType, headers);

                return (data, rawResponse);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error making POST request to: {url}");
                return (null, "Operation Failed.");
            }
        }

        public async Task<(T?, string)> MakeHttpRequest<T>(string clientName, string url, HttpMethod method, object? payload = null, Dictionary<string, string>? headers = null, string? token = null) where T : class
        {
            try
            {
                Console.WriteLine($"Making {method.Method} request to: {url}");

                var client = _httpClientFactory.CreateClient(clientName);

                // Add Authorization header if token is provided
                if (!string.IsNullOrEmpty(token))
                {
                    client.DefaultRequestHeaders.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                }

                // Add any additional headers
                if (headers != null)
                {
                    foreach (var header in headers)
                    {
                        client.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }

                HttpRequestMessage request = new HttpRequestMessage(method, url);

                // Add payload if method is POST or PUT
                if ((method == HttpMethod.Post || method == HttpMethod.Put) && payload != null)
                {
                    string jsonPayload = JsonSerializer.Serialize(payload);
                    request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                }

                var response = await client.SendAsync(request);

                var contentString = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    Console.WriteLine($"Request failed with status code: {response.StatusCode}, Body: {contentString}");
                    return (null, "Operation Failed.");
                }

                var deserialized = JsonSerializer.Deserialize<T>(contentString);
                return (deserialized, "Success");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error making {method.Method} request to: {url}, Exception: {ex.Message}");
                return (null, "Operation Failed.");
            }
        }

        /// <summary>
        /// Posts <paramref name="payload"/> to the tenant's webhook with its secret header. Returns <c>true</c> for a
        /// 2xx answer and <c>false</c> otherwise; never throws. Logs carry the receiver's host and status only: never
        /// the path, query, user-info, headers, bodies or a serialized request, response or exception (SPEC9).
        /// </summary>
        public async Task<bool> MakeHttpRequestForWebhook(object payload, BlocksWebhook webhook)
        {
            var host = HostOf(webhook.Url);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, webhook.Url);
                using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, webhook.ContentType);
                request.Content = content;

                // Without validation: Add parses known headers (Authorization, ...) and throws a FormatException
                // that quotes the value, which would carry the secret into the logs. The value is sent as stored.
                if (webhook.BlocksWebhookSecret != null
                    && !request.Headers.TryAddWithoutValidation(webhook.BlocksWebhookSecret.HeaderKey, webhook.BlocksWebhookSecret.Secret))
                {
                    _logger.LogError("Webhook delivery failed: the secret header could not be added. Host: {Host}", host);
                    return false;
                }

                using var response = await MakeRequestAsync(request);
                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation("Webhook delivered. Host: {Host}, StatusCode: {StatusCode}", host, (int)response.StatusCode);
                    return true;
                }

                _logger.LogError("Webhook delivery failed. Host: {Host}, StatusCode: {StatusCode}", host, (int)response.StatusCode);
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Webhook delivery failed. Host: {Host}", host);
                return false;
            }
        }

        /// <summary>
        /// Sends the request with the injected client. Logs the method, the target host, the status code and the
        /// elapsed time only: the full URL can carry a token and the request headers carry the webhook secret.
        /// </summary>
        public async Task<HttpResponseMessage> MakeRequestAsync(HttpRequestMessage httpRequestMessage)
        {
            var host = httpRequestMessage.RequestUri is { IsAbsoluteUri: true } uri ? uri.Host : _httpClient.BaseAddress?.Host;
            var started = Stopwatch.GetTimestamp();

            try
            {
                var response = await _httpClient.SendAsync(httpRequestMessage);

                _logger.LogInformation("Completed the HTTP request. Method: {Method}, Host: {Host}, StatusCode: {StatusCode}, ElapsedMs: {ElapsedMs}",
                    httpRequestMessage.Method, host, (int)response.StatusCode, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                return response;
            }
            catch (BrokenCircuitException ex)
            {
                _logger.LogError(ex, "Circuit breaker open for the HTTP request. Method: {Method}, Host: {Host}, ElapsedMs: {ElapsedMs}",
                    httpRequestMessage.Method, host, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                throw;
            }
        }

        private static string HostOf(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "(invalid url)";
    }
}
