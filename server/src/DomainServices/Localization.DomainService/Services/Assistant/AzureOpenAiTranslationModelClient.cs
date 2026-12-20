using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Polly.CircuitBreaker;
using System.Globalization;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// Azure OpenAI chat completions: the endpoint from <c>AzureAIEndpoint</c>, the encrypted API key in the
    /// <c>api-key</c> header, model <see cref="AiCompletionModel.ModelName"/>, no <c>max_tokens</c>. The request code
    /// <see cref="AssistantService"/> used before, with the same failure classes; it logs only the request start and
    /// end (method, host, status). Failures are returned for the caller to log.
    /// </summary>
    public sealed class AzureOpenAiTranslationModelClient : ITranslationModelClient
    {
        public const string ContentFilterCode = ChatCompletionResponseReader.ContentFilterCode;

        private readonly ILogger _logger;
        private readonly IConfiguration _configuration;
        private readonly HttpClient _httpClient;
        private readonly ILocalizationSecret _localizationSecret;
        private readonly TimeProvider _timeProvider;

        public AzureOpenAiTranslationModelClient(ILogger logger, IConfiguration configuration, HttpClient httpClient,
            ILocalizationSecret localizationSecret, TimeProvider? timeProvider = null)
        {
            _logger = logger;
            _configuration = configuration;
            _httpClient = httpClient;
            _localizationSecret = localizationSecret;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public async Task<ModelCompletion> CompleteAsync(IReadOnlyList<ModelMessage> messages, double temperature, ModelJsonSchema? jsonSchema,
            CancellationToken cancellationToken)
        {
            try
            {
                double.TryParse(_configuration["ChatGptTemperature"], NumberStyles.Float, CultureInfo.InvariantCulture, out var configured);
                TemperatureValidator(configured);
                TemperatureValidator(temperature);

                var encryptedSecret = GetEncryptedSecret();
                if (string.IsNullOrEmpty(encryptedSecret))
                {
                    throw new ArgumentException(
                        "AzureOpenAIEncryptedSecret is not set. " +
                        "Add it to Azure vault or to the blocks-secret-localization Mongo Secrets document.");
                }

                var secret = GetDecryptedSecret(encryptedSecret);
                var endpoint = ResolveAzureEndpoint();
                if (string.IsNullOrWhiteSpace(endpoint))
                {
                    throw new ArgumentException(
                        "AzureAIEndpoint is not configured. " +
                        "Add AzureAIEndpoint to the blocks-secret-localization Mongo Secrets document, " +
                        "or set AiCompletionUrl for local override.");
                }

                var payload = BuildPayload(messages, temperature, jsonSchema);
                var httpRequest = AssistantService.PrepareHttpRequest(endpoint, HttpMethod.Post, JsonConvert.SerializeObject(payload));
                var httpResponse = await MakeRequestAsync(httpRequest, secret, cancellationToken);
                return Classify(httpResponse);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Cancelled by the caller's per-call or budget limit: the caller logs that once.
                throw;
            }
            catch (Exception ex)
            {
                return ChatCompletionResponseReader.FromException(ex);
            }
        }

        /// <summary>
        /// The request body: today's single-item payload, plus <c>response_format</c> only when a schema is given.
        /// </summary>
        public static AiCompletionModel BuildPayload(IReadOnlyList<ModelMessage> messages, double temperature, ModelJsonSchema? jsonSchema) => new()
        {
            model = AiCompletionModel.ModelName,
            messages = messages.Select(m => new Message { role = m.Role, content = m.Content }).ToList(),
            temperature = temperature,
            response_format = jsonSchema == null
                ? null
                : new JObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JObject
                    {
                        ["name"] = jsonSchema.Name,
                        ["strict"] = true,
                        ["schema"] = jsonSchema.Schema
                    }
                }
        };

        /// <summary>No answer at all is retryable; an answer is classified by <see cref="ChatCompletionResponseReader"/>.</summary>
        private static ModelCompletion Classify(RestResponse? httpResponse) =>
            httpResponse == null
                ? new ModelCompletion { Failure = ModelFailure.Retryable }
                : ChatCompletionResponseReader.Classify(httpResponse.HttpStatusCode, (string?)httpResponse.ResponseData, httpResponse.RetryAfter);

        private static void TemperatureValidator(double temperature)
        {
            if (!SuggestLanguageRequest.IsValidTemperature(temperature))
            {
                throw new ArgumentException("Invalid Temperature Value");
            }
        }

        /// <summary>
        /// Azure Chat Completions URL from Mongo <c>blocks-secret-localization</c>
        /// / vault, with optional <c>AiCompletionUrl</c> local fallback.
        /// </summary>
        public string? ResolveAzureEndpoint() =>
            FirstNonEmpty(
                _configuration["AzureAIEndpoint"],
                _localizationSecret.AzureAIEndpoint,
                _configuration["AiCompletionUrl"]);

        /// <summary>
        /// Encrypted Azure API key from Mongo / configuration first, then vault.
        /// Does not read <c>ChatGptEncryptedSecret</c>.
        /// </summary>
        public string? GetEncryptedSecret() =>
            FirstNonEmpty(
                _configuration["AzureOpenAIEncryptedSecret"],
                _localizationSecret.AzureOpenAIEncryptedSecret);

        /// <summary>
        /// AES unwrap key from Mongo / configuration first, then vault.
        /// Does not read <c>ChatGptEncryptionKey</c>.
        /// </summary>
        public string? GetEncryptionKey() =>
            FirstNonEmpty(
                _configuration["AzureAIEncryptionKey"],
                _localizationSecret.AzureAIEncryptionKey);

        private string GetDecryptedSecret(string encryptedText)
        {
            var key = GetEncryptionKey();
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException(
                    "AzureAIEncryptionKey is not set. " +
                    "Add it to Azure vault or to the blocks-secret-localization Mongo Secrets document.");
            }

            var salt = GetSalt();

            if (salt is null)
            {
                throw new ArgumentException("Salt is null");
            }

            return AssistantService.Decrypt(encryptedText, key, salt);
        }

        /// <summary>
        /// Localization <c>Salt</c> from Mongo KeyPairs (base64 string, e.g.
        /// <c>AQIDBAUGBwg=</c>) or from an appsettings byte array. Mongo's
        /// scalar value wins over leftover <c>Salt:0</c> children from
        /// appsettings — ConfigurationBinder would otherwise bind the hex-string
        /// array and ignore the base64.
        /// </summary>
        public byte[] GetSalt()
        {
            var saltText = _configuration["Salt"];
            if (!string.IsNullOrWhiteSpace(saltText))
            {
                var decoded = AssistantService.TryDecodeBase64Salt(saltText);
                if (decoded is { Length: > 0 })
                {
                    return decoded;
                }
            }

            return _configuration.GetSection("Salt").Get<byte[]>();
        }

        public async Task<RestResponse> MakeRequestAsync(HttpRequestMessage httpRequestMessage, string secret, CancellationToken cancellationToken = default)
        {
            var response = new RestResponse();

            try
            {
                var endpointHost = httpRequestMessage.RequestUri?.Host;
                _logger.LogInformation("Started processing the API request. MethodType: {MethodType}, EndpointHost: {EndpointHost}",
                    httpRequestMessage.Method, endpointHost);

                AssistantService.ApplyApiKeyHeader(httpRequestMessage, secret);

                // The call gate is held by the caller around the whole exchange, the response body included.
                var requestResponse = await _httpClient.SendAsync(httpRequestMessage, cancellationToken);

                response.HttpStatusCode = requestResponse.StatusCode;
                response.RetryAfter = AssistantService.ReadRetryAfter(requestResponse, _timeProvider.GetUtcNow());
                response.ResponseData = await requestResponse.Content.ReadAsStringAsync(cancellationToken);

                _logger.LogInformation("Completed processing the API request. MethodType: {MethodType}, EndpointHost: {EndpointHost}, HttpStatusCode: {HttpStatusCode}",
                    httpRequestMessage.Method, endpointHost, response.HttpStatusCode);
            }
            catch (BrokenCircuitException ex)
            {
                throw new InvalidOperationException(
                    $"Circuit breaker is open for Azure OpenAI request. Method={httpRequestMessage.Method}, EndpointHost={httpRequestMessage.RequestUri?.Host}",
                    ex);
            }

            return response;
        }

        private static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }
}
