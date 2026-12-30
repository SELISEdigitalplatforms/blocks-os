using System.Net;
using System.Text;
using FluentAssertions;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Localization.DomainService.Tests.Services.Assistant
{
    /// <summary>
    /// #347 §6.2: the Azure OpenAI client behind <see cref="ITranslationModelClient"/>: today's payload without a schema,
    /// <c>response_format</c> with one, the failure classes (incl. both content-filter forms), <c>usage</c> and Retry-After.
    /// </summary>
    public class AzureOpenAiTranslationModelClientTests
    {
        private static readonly byte[] _salt = { 1, 2, 3, 4, 5, 6, 7, 8 };
        private readonly Mock<ILogger> _logger = new();

        private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
        {
            public List<string> Bodies { get; } = new();
            public List<HttpRequestMessage> Requests { get; } = new();

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Requests.Add(request);
                Bodies.Add(request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
                return reply(request);
            }
        }

        private static IConfiguration Config(params (string Key, string? Value)[] values)
        {
            var settings = new Dictionary<string, string?>
            {
                ["AzureAIEndpoint"] = "https://test.cognitiveservices.azure.com/openai/deployments/x/chat/completions?api-version=2024-10-21",
                ["ChatGptTemperature"] = "0.1",
                ["Salt"] = Convert.ToBase64String(_salt)
            };
            foreach (var (key, value) in values) settings[key] = value;
            return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        }

        private static ILocalizationSecret Secret(string? encrypted = null)
        {
            var secret = new Mock<ILocalizationSecret>();
            secret.SetupGet(s => s.AzureAIEncryptionKey).Returns("dummy-encryption-key");
            secret.SetupGet(s => s.AzureOpenAIEncryptedSecret).Returns(encrypted ?? Encrypt("sk-test", "dummy-encryption-key", _salt));
            return secret.Object;
        }

        private static string Encrypt(string plainText, string key, byte[] salt)
        {
            using var aes = System.Security.Cryptography.Aes.Create();
            var kdf = new System.Security.Cryptography.Rfc2898DeriveBytes(key, salt);
            aes.Key = kdf.GetBytes(aes.KeySize / 8);
            aes.IV = kdf.GetBytes(aes.BlockSize / 8);
            using var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);
            using var ms = new MemoryStream();
            using (var cs = new System.Security.Cryptography.CryptoStream(ms, encryptor, System.Security.Cryptography.CryptoStreamMode.Write))
            using (var sw = new StreamWriter(cs)) { sw.Write(plainText); }
            return Convert.ToBase64String(ms.ToArray());
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status) { Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json") };

        private static HttpResponseMessage Answer(string? content, string finishReason = "stop") => Json(HttpStatusCode.OK, new
        {
            choices = new[] { new { message = new { role = "assistant", content }, finish_reason = finishReason } },
            usage = new { prompt_tokens = 120, completion_tokens = 30, total_tokens = 150 }
        });

        private (AzureOpenAiTranslationModelClient Client, StubHandler Handler) Client(Func<HttpRequestMessage, HttpResponseMessage> reply,
            IConfiguration? configuration = null, ILocalizationSecret? secret = null)
        {
            var handler = new StubHandler(reply);
            return (new AzureOpenAiTranslationModelClient(_logger.Object, configuration ?? Config(), new HttpClient(handler), secret ?? Secret()), handler);
        }

        private static readonly IReadOnlyList<ModelMessage> _messages = AiCompletionModel.SingleItemMessages("Translate this");

        // ---- payload ----

        [Fact]
        public async Task Without_a_schema_the_payload_is_exactly_todays_single_item_payload()
        {
            var (client, handler) = Client(_ => Answer("Hallo"));

            await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            var expected = JsonConvert.SerializeObject(new AiCompletionModel().ConstructCommand("Translate this", 0.1));
            handler.Bodies.Should().ContainSingle().Which.Should().Be(expected);
            handler.Bodies[0].Should().NotContain("response_format").And.NotContain("max_tokens");
            handler.Requests[0].Headers.GetValues("api-key").Should().Equal("sk-test");
        }

        [Fact]
        public async Task With_a_schema_the_payload_carries_a_strict_json_schema_response_format()
        {
            var (client, handler) = Client(_ => Answer("{\"items\":[]}"));
            var schema = TranslationBatchPromptBuilder.JsonSchema();

            await client.CompleteAsync(_messages, 0.1, schema, CancellationToken.None);

            var body = JObject.Parse(handler.Bodies.Single());
            body["model"]!.Value<string>().Should().Be("gpt-4o-mini");
            body["temperature"]!.Value<double>().Should().Be(0.1);
            body["response_format"]!["type"]!.Value<string>().Should().Be("json_schema");
            body["response_format"]!["json_schema"]!["name"]!.Value<string>().Should().Be("translations");
            body["response_format"]!["json_schema"]!["strict"]!.Value<bool>().Should().BeTrue();
            JToken.DeepEquals(body["response_format"]!["json_schema"]!["schema"], JObject.Parse(TranslationBatchPromptBuilder.SchemaJson)).Should().BeTrue();
            body.ContainsKey("max_tokens").Should().BeFalse();
        }

        // ---- answers ----

        [Fact]
        public async Task A_200_returns_its_text_finish_reason_and_token_counts()
        {
            var (client, _) = Client(_ => Answer("Hallo", "length"));

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Text.Should().Be("Hallo");
            completion.FinishReason.Should().Be("length");
            completion.Failure.Should().BeNull();
            completion.PromptTokens.Should().Be(120);
            completion.CompletionTokens.Should().Be(30);
            completion.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        [Fact]
        public async Task A_200_finishing_with_content_filter_is_content_filtered_without_text()
        {
            var (client, _) = Client(_ => Answer("partial", "content_filter"));

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.ContentFiltered);
            completion.Text.Should().BeNull();
        }

        public static IEnumerable<object[]> NoContentBodies()
        {
            yield return new object[] { "null content", JsonConvert.SerializeObject(new { choices = new[] { new { message = new { role = "assistant", content = (string?)null }, finish_reason = "stop" } } }) };
            yield return new object[] { "refusal", "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"refusal\":\"I cannot help\"},\"finish_reason\":\"stop\"}]}" };
            yield return new object[] { "unreadable body", "<html>oops" };
            yield return new object[] { "empty body", "" };
            yield return new object[] { "no choices", "{\"choices\":[]}" };
        }

        [Theory]
        [MemberData(nameof(NoContentBodies))]
        public async Task A_200_without_usable_content_has_a_null_text_and_no_failure(string _, string body)
        {
            var (client, _) = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Text.Should().BeNull();
            completion.Failure.Should().BeNull();
        }

        [Fact]
        public async Task A_429_is_retryable_throttled_and_carries_the_retry_after()
        {
            var (client, _) = Client(_ =>
            {
                var response = Json(HttpStatusCode.TooManyRequests, new { error = new { code = "429" } });
                response.Headers.TryAddWithoutValidation("retry-after-ms", "7000");
                return response;
            });

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.Retryable);
            completion.Throttled.Should().BeTrue();
            completion.RetryAfter.Should().Be(TimeSpan.FromSeconds(7));
        }

        [Theory]
        [InlineData(HttpStatusCode.RequestTimeout)]
        [InlineData(HttpStatusCode.InternalServerError)]
        [InlineData(HttpStatusCode.BadGateway)]
        [InlineData(HttpStatusCode.ServiceUnavailable)]
        [InlineData(HttpStatusCode.GatewayTimeout)]
        public async Task Transient_statuses_are_retryable_and_not_throttled(HttpStatusCode status)
        {
            var (client, _) = Client(_ => Json(status, new { }));

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.Retryable);
            completion.Throttled.Should().BeFalse();
            completion.RetryAfter.Should().BeNull();
        }

        [Fact]
        public async Task A_400_with_error_code_content_filter_is_content_filtered()
        {
            var (client, _) = Client(_ => Json(HttpStatusCode.BadRequest, new { error = new { code = "content_filter", message = "prompt text here" } }));

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.ContentFiltered);
            completion.ErrorCode.Should().Be("content_filter");
            completion.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        [Theory]
        [InlineData(HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"invalid_request_error\"}}", "invalid_request_error")]
        [InlineData(HttpStatusCode.BadRequest, "{}", "none")]
        [InlineData(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"DeploymentNotFound\"}}", "DeploymentNotFound")]
        [InlineData(HttpStatusCode.Unauthorized, "not json", "none")]
        public async Task Any_other_error_status_is_non_retryable_with_only_its_error_code(HttpStatusCode status, string body, string code)
        {
            var (client, _) = Client(_ => new HttpResponseMessage(status) { Content = new StringContent(body) });

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.NonRetryable);
            completion.ErrorCode.Should().Be(code);
        }

        [Fact]
        public async Task A_network_error_is_retryable_and_returned_not_thrown()
        {
            var (client, _) = Client(_ => throw new HttpRequestException("connection reset"));

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.Retryable);
            completion.Error.Should().BeOfType<HttpRequestException>();
        }

        public static IEnumerable<object[]> ConfigurationErrors()
        {
            yield return new object[] { "missing secret", Config(), Secret(encrypted: "") };
            yield return new object[] { "missing endpoint", Config(("AzureAIEndpoint", null)), Secret() };
            yield return new object[] { "invalid configured temperature", Config(("ChatGptTemperature", "1.5")), Secret() };
            yield return new object[] { "decryption failure", Config(), Secret(encrypted: "not-base64!") };
        }

        [Theory]
        [MemberData(nameof(ConfigurationErrors))]
        public async Task A_configuration_error_is_non_retryable_and_sends_nothing(string _, IConfiguration configuration, ILocalizationSecret secret)
        {
            var (client, handler) = Client(_ => Answer("x"), configuration, secret);

            var completion = await client.CompleteAsync(_messages, 0.1, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.NonRetryable);
            completion.Error.Should().NotBeNull();
            handler.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task An_invalid_request_temperature_is_non_retryable()
        {
            var (client, handler) = Client(_ => Answer("x"));

            var completion = await client.CompleteAsync(_messages, 2.0, null, CancellationToken.None);

            completion.Failure.Should().Be(ModelFailure.NonRetryable);
            handler.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task The_callers_cancellation_propagates()
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var (client, _) = Client(_ => Answer("x"));

            var act = () => client.CompleteAsync(_messages, 0.1, null, cancelled.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }
    }
}
