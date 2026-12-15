using Newtonsoft.Json;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// Chat completions on a resolved Blocks Agents model (spec #374 §6.7): one raw HTTP request per call to
    /// <see cref="TranslationModelResolution.ChatCompletionsUrl"/>, today's payload with the entry's model name, the key
    /// as <c>api-key</c> (<c>azure</c>) or a Bearer token (<c>openai</c>), and the same classification as the Azure client
    /// (<see cref="ChatCompletionResponseReader"/>). No SDK and no retry of its own: retries, budgets and gates stay with
    /// <see cref="AssistantService"/>. Failures are returned; the caller's cancellation propagates.
    /// </summary>
    public sealed class BlocksAgentsTranslationModelClient : ITranslationModelClient
    {
        private readonly HttpClient _httpClient;
        private readonly TranslationModelResolution _model;
        private readonly TimeProvider _timeProvider;

        public BlocksAgentsTranslationModelClient(HttpClient httpClient, TranslationModelResolution model, TimeProvider? timeProvider = null)
        {
            ArgumentNullException.ThrowIfNull(model);
            if (!model.Succeeded)
                throw new ArgumentException("The model is not resolved.", nameof(model));
            _httpClient = httpClient;
            _model = model;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public async Task<ModelCompletion> CompleteAsync(IReadOnlyList<ModelMessage> messages, double temperature, ModelJsonSchema? jsonSchema,
            CancellationToken cancellationToken)
        {
            if (!SuggestLanguageRequest.IsValidTemperature(temperature))
                return ChatCompletionResponseReader.FromException(new ArgumentException("Invalid Temperature Value"));

            try
            {

                var payload = AzureOpenAiTranslationModelClient.BuildPayload(messages, temperature, jsonSchema);
                payload.model = _model.ModelName;
                using var request = AssistantService.PrepareHttpRequest(_model.ChatCompletionsUrl, HttpMethod.Post, JsonConvert.SerializeObject(payload));
                ApplyKey(request);

                using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var retryAfter = AssistantService.ReadRetryAfter(response, _timeProvider.GetUtcNow());
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return ChatCompletionResponseReader.Classify(response.StatusCode, body, retryAfter);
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

        private void ApplyKey(HttpRequestMessage request)
        {
            request.Headers.Remove("Authorization");
            request.Headers.Remove("api-key");
            if (_model.AuthHeader == ModelAuthHeader.ApiKey)
                request.Headers.TryAddWithoutValidation("api-key", _model.Key);
            else
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _model.Key);
        }
    }
}
