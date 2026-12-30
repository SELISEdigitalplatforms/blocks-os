using System.Net;
using FluentAssertions;
using Localization.DomainService.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Polly.CircuitBreaker;
using Xunit;
using static Localization.DomainService.Tests.Services.Assistant.BlocksAgents.BlocksAgentsFixture;

namespace Localization.DomainService.Tests.Services.Assistant.BlocksAgents
{
    /// <summary>
    /// Spec #374 §6.7: the Blocks Agents client's URL, headers and body for <c>azure</c> and <c>openai</c>, with and
    /// without a schema (H1 to H3); the failure classification mirroring <see cref="AzureOpenAiTranslationModelClientTests"/>
    /// for both providers (C10); one request per call and the caller's cancellation (C14); no key in any error (C13).
    /// </summary>
    public class BlocksAgentsTranslationModelClientTests
    {
        private static readonly IReadOnlyList<ModelMessage> _messages = AiCompletionModel.SingleItemMessages("Translate this");

        public static TheoryData<string> Providers => new() { "azure", "openai" };

        private static TranslationModelResolution Model(string provider = "azure", string url = AzureUrl, string modelName = ModelName) =>
            TranslationModelResolution.Success(ModelId, provider, modelName, new Uri(url),
                provider == "azure" ? ModelAuthHeader.ApiKey : ModelAuthHeader.Bearer, ApiKeyValue);

        private static (BlocksAgentsTranslationModelClient Client, RecordingHandler Handler) Client(Func<HttpRequestMessage, HttpResponseMessage> reply,
            string provider = "azure")
        {
            var handler = new RecordingHandler(reply);
            var url = provider == "azure" ? AzureUrl : "https://api.openai.com/v1/chat/completions";
            return (new BlocksAgentsTranslationModelClient(new HttpClient(handler), Model(provider, url)), handler);
        }

        // ---- request (H1, H2, H3, Ex 1, Ex 3) ----

        [Fact]
        public async Task H1_an_azure_call_posts_todays_payload_with_the_model_name_and_the_api_key_header()
        {
            var (client, handler) = Client(_ => Answer("Hallo"));

            await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            var (request, body) = handler.Requests.Single();
            request.Method.Should().Be(HttpMethod.Post);
            request.RequestUri!.AbsoluteUri.Should().Be(AzureUrl);
            request.Headers.GetValues("api-key").Should().Equal(ApiKeyValue);
            request.Headers.Contains("Authorization").Should().BeFalse();
            body.Should().Be(JsonConvert.SerializeObject(new AiCompletionModel().ConstructCommand("Translate this", 0.1)));
            body.Should().NotContain("response_format").And.NotContain("max_tokens");
        }

        [Fact]
        public async Task The_body_carries_the_entrys_model_name()
        {
            var handler = new RecordingHandler(_ => Answer("x"));
            var client = new BlocksAgentsTranslationModelClient(new HttpClient(handler), Model(modelName: "mini-prod"));

            await client.CompleteAsync(_messages, 0.3, null, CancellationToken.None);

            var body = JObject.Parse(handler.Requests.Single().Body);
            body["model"]!.Value<string>().Should().Be("mini-prod");
            body["temperature"]!.Value<double>().Should().Be(0.3);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task H2_a_batch_call_carries_the_strict_json_schema(string provider)
        {
            var (client, handler) = Client(_ => Answer("{\"items\":[]}"), provider);

            await client.CompleteAsync(_messages, 0.1, TranslationBatchPromptBuilder.JsonSchema(), CancellationToken.None);

            var body = JObject.Parse(handler.Requests.Single().Body);
            body["response_format"]!["type"]!.Value<string>().Should().Be("json_schema");
            body["response_format"]!["json_schema"]!["name"]!.Value<string>().Should().Be("translations");
            body["response_format"]!["json_schema"]!["strict"]!.Value<bool>().Should().BeTrue();
            JToken.DeepEquals(body["response_format"]!["json_schema"]!["schema"], JObject.Parse(TranslationBatchPromptBuilder.SchemaJson)).Should().BeTrue();
            body.ContainsKey("max_tokens").Should().BeFalse();
        }

        [Fact]
        public async Task H3_an_openai_call_sends_a_bearer_token_and_no_api_key_header()
        {
            var (client, handler) = Client(_ => Answer("Hallo"), "openai");

            await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            var request = handler.Requests.Single().Request;
            request.RequestUri!.AbsoluteUri.Should().Be("https://api.openai.com/v1/chat/completions");
            request.Headers.Authorization!.Scheme.Should().Be("Bearer");
            request.Headers.Authorization.Parameter.Should().Be(ApiKeyValue);
            request.Headers.Contains("api-key").Should().BeFalse();
        }

        [Fact]
        public void Only_a_resolved_model_makes_a_client()
        {
            var act = () => new BlocksAgentsTranslationModelClient(new HttpClient(), TranslationModelResolution.Failure(TranslationModelCauses.NoKey, ModelId));

            act.Should().Throw<ArgumentException>();
        }

        // ---- answers (C10) ----

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task A_200_returns_its_text_finish_reason_and_token_counts(string provider)
        {
            var (client, _) = Client(_ => Answer("Hallo", "length"), provider);

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Text.Should().Be("Hallo");
            completion.FinishReason.Should().Be("length");
            completion.Failure.Should().BeNull();
            completion.PromptTokens.Should().Be(120);
            completion.CompletionTokens.Should().Be(30);
            completion.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task A_200_finishing_with_content_filter_is_content_filtered_without_text(string provider)
        {
            var (client, _) = Client(_ => Answer("partial", "content_filter"), provider);

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.ContentFiltered);
            completion.Text.Should().BeNull();
        }

        public static IEnumerable<object[]> NoContentBodies()
        {
            foreach (var provider in new[] { "azure", "openai" })
            {
                yield return new object[] { provider, JsonConvert.SerializeObject(new { choices = new[] { new { message = new { role = "assistant", content = (string?)null }, finish_reason = "stop" } } }) };
                yield return new object[] { provider, "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"refusal\":\"I cannot help\"},\"finish_reason\":\"stop\"}]}" };
                yield return new object[] { provider, "<html>oops" };
                yield return new object[] { provider, "" };
                yield return new object[] { provider, "{\"choices\":[]}" };
            }
        }

        [Theory]
        [MemberData(nameof(NoContentBodies))]
        public async Task A_200_without_usable_content_has_a_null_text_and_no_failure(string provider, string body)
        {
            var (client, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }, provider);

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Text.Should().BeNull();
            completion.Failure.Should().BeNull();
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task Ex8_a_429_is_retryable_throttled_and_carries_retry_after_ms(string provider)
        {
            var (client, _) = Client(_ =>
            {
                var response = Json(HttpStatusCode.TooManyRequests, new { error = new { code = "429" } });
                response.Headers.TryAddWithoutValidation("retry-after-ms", "3000");
                return response;
            }, provider);

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.Retryable);
            completion.Throttled.Should().BeTrue();
            completion.RetryAfter.Should().Be(TimeSpan.FromSeconds(3));
            completion.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task A_429_with_a_retry_after_delta_carries_it(string provider)
        {
            var (client, _) = Client(_ =>
            {
                var response = Json(HttpStatusCode.TooManyRequests, new { });
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(4));
                return response;
            }, provider);

            (await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None)).RetryAfter.Should().Be(TimeSpan.FromSeconds(4));
        }

        public static IEnumerable<object[]> TransientStatuses()
        {
            foreach (var provider in new[] { "azure", "openai" })
                foreach (var status in new[] { HttpStatusCode.RequestTimeout, HttpStatusCode.InternalServerError, HttpStatusCode.BadGateway, HttpStatusCode.ServiceUnavailable, HttpStatusCode.GatewayTimeout })
                    yield return new object[] { provider, status };
        }

        [Theory]
        [MemberData(nameof(TransientStatuses))]
        public async Task Transient_statuses_are_retryable_and_not_throttled(string provider, HttpStatusCode status)
        {
            var (client, _) = Client(_ => Json(status, new { }), provider);

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.Retryable);
            completion.Throttled.Should().BeFalse();
            completion.RetryAfter.Should().BeNull();
            completion.StatusCode.Should().Be(status);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task A_400_with_error_code_content_filter_is_content_filtered(string provider)
        {
            var (client, _) = Client(_ => Json(HttpStatusCode.BadRequest, new { error = new { code = "content_filter", message = "prompt text here" } }), provider);

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.ContentFiltered);
            completion.ErrorCode.Should().Be("content_filter");
            completion.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        public static IEnumerable<object[]> OtherErrors()
        {
            foreach (var provider in new[] { "azure", "openai" })
            {
                yield return new object[] { provider, HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"invalid_request_error\"}}", "invalid_request_error" };
                yield return new object[] { provider, HttpStatusCode.BadRequest, "{}", "none" };
                yield return new object[] { provider, HttpStatusCode.NotFound, "{\"error\":{\"code\":\"DeploymentNotFound\"}}", "DeploymentNotFound" };
                yield return new object[] { provider, HttpStatusCode.Unauthorized, "not json", "none" };
            }
        }

        [Theory]
        [MemberData(nameof(OtherErrors))]
        public async Task Any_other_error_status_is_non_retryable_with_only_its_error_code(string provider, HttpStatusCode status, string body, string code)
        {
            var (client, _) = Client(_ => new HttpResponseMessage(status) { Content = new StringContent(body) }, provider);

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.NonRetryable);
            completion.ErrorCode.Should().Be(code);
            completion.StatusCode.Should().Be(status);
        }

        public static IEnumerable<object[]> RetryableErrors()
        {
            foreach (var provider in new[] { "azure", "openai" })
            {
                yield return new object[] { provider, new HttpRequestException("connection reset") };
                yield return new object[] { provider, new IOException("broken pipe") };
                yield return new object[] { provider, new TaskCanceledException("HttpClient.Timeout") };
            }
        }

        [Theory]
        [MemberData(nameof(RetryableErrors))]
        public async Task A_network_error_or_timeout_is_retryable_and_returned_not_thrown(string provider, Exception error)
        {
            var (client, _) = Client(_ => throw error, provider);

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.Retryable);
            completion.Error.Should().BeSameAs(error);
            completion.StatusCode.Should().BeNull();
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task An_open_circuit_or_any_other_exception_is_non_retryable(string provider)
        {
            var (client, _) = Client(_ => throw new BrokenCircuitException("open"), provider);
            (await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None)).Failure.Should().Be(ModelFailure.NonRetryable);

            var (other, _) = Client(_ => throw new InvalidOperationException("bad"), provider);
            (await other.CompleteAsync(_messages, 0.1, null, CancellationToken.None)).Failure.Should().Be(ModelFailure.NonRetryable);
        }

        [Theory]
        [InlineData(2.0)]
        [InlineData(-0.1)]
        [InlineData(double.NaN)]
        public async Task An_invalid_temperature_is_non_retryable_and_sends_nothing(double temperature)
        {
            var (client, handler) = Client(_ => Answer("x"));

            var completion = await client.CompleteAsync(_messages, temperature, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.NonRetryable);
            completion.Error.Should().BeOfType<ArgumentException>();
            handler.Requests.Should().BeEmpty();
        }

        // ---- C14 ----

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task C14_one_call_sends_exactly_one_request_even_when_it_fails(string provider)
        {
            var (client, handler) = Client(_ => Json(HttpStatusCode.ServiceUnavailable, new { }), provider);

            await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            handler.Requests.Should().ContainSingle();
        }

        [Fact]
        public async Task C14_the_callers_cancellation_propagates()
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var (client, _) = Client(_ => Answer("x"));

            var act = () => client.CompleteAsync(_messages, 0.1, null, cancelled.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        [Fact]
        public async Task C13_no_failure_carries_the_key()
        {
            var (client, _) = Client(_ => throw new HttpRequestException("connection reset"));
            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Error!.ToString().Should().NotContain(ApiKeyValue);
            completion.ErrorCode.Should().BeNull();
        }
    }
}
