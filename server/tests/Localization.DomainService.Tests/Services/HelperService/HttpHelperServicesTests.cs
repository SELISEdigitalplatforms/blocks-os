using Blocks.Genesis;
using Blocks.TestSupport;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Entities;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Polly.CircuitBreaker;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using Xunit;

namespace Localization.DomainService.Tests
{
    public sealed class HttpHelperServicesTests : IDisposable
    {
        private readonly List<IDisposable> _disposables = new();

        public void Dispose()
        {
            _disposables.ForEach(d => d.Dispose());
        }

        private readonly Mock<IHttpService> _httpServiceMock;
        private readonly Mock<IHttpClientFactory> _httpClientFactoryMock;
        private readonly Mock<ILogger<HttpHelperServices>> _loggerMock;

        public HttpHelperServicesTests()
        {
            _httpServiceMock = new Mock<IHttpService>();
            _httpClientFactoryMock = new Mock<IHttpClientFactory>();
            _loggerMock = new Mock<ILogger<HttpHelperServices>>();
        }
        

        [Fact]
        public async Task MakeHttpGetRequest_ReturnsData()
        {
            var response = new SampleDto { Value = "ok" };

            // Use Returns with delegate to avoid expression tree limitations with optional parameters
            _httpServiceMock
                .Setup(x => x.Get<SampleDto>(It.IsAny<string>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult((response, "raw")));

            var service = new HttpHelperServices(_httpServiceMock.Object, _httpClientFactoryMock.Object, _loggerMock.Object, new HttpClient(new PassThroughHandler()));

            var (data, raw) = await service.MakeHttpGetRequest<SampleDto>("http://test");

            data.Should().NotBeNull();
            data!.Value.Should().Be("ok");
            raw.Should().Be("raw");
        }

        [Fact]
        public async Task MakeHttpPostRequest_ReturnsData()
        {
            var response = new SampleDto { Value = "posted" };

            _httpServiceMock
                .Setup(x => x.Post<SampleDto>(It.IsAny<object>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult((response, "raw")));

            var service = new HttpHelperServices(_httpServiceMock.Object, _httpClientFactoryMock.Object, _loggerMock.Object, new HttpClient(new PassThroughHandler()));

            var (data, raw) = await service.MakeHttpPostRequest<SampleDto>(new { }, "http://post");

            data.Should().NotBeNull();
            data!.Value.Should().Be("posted");
            raw.Should().Be("raw");
        }

        [Fact]
        public async Task MakeHttpRequest_Success_ReturnsDeserializedObject()
        {
            var handler = new StubHttpMessageHandler(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent(JsonSerializer.Serialize(new SampleDto { Value = "success" }))
            });
            var client = new HttpClient(handler);
            _httpClientFactoryMock.Setup(x => x.CreateClient("default")).Returns(client);

            var service = new HttpHelperServices(_httpServiceMock.Object, _httpClientFactoryMock.Object, _loggerMock.Object, new HttpClient(new PassThroughHandler()));

            var (data, status) = await service.MakeHttpRequest<SampleDto>("default", "http://example.com", HttpMethod.Get);

            data.Should().NotBeNull();
            data!.Value.Should().Be("success");
            status.Should().Be("Success");
        }

        [Fact]
        public async Task MakeHttpRequest_Failure_ReturnsOperationFailed()
        {
            var handler = new StubHttpMessageHandler(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.InternalServerError,
                Content = new StringContent("error")
            });
            var client = new HttpClient(handler);
            _httpClientFactoryMock.Setup(x => x.CreateClient("default")).Returns(client);

            var service = new HttpHelperServices(_httpServiceMock.Object, _httpClientFactoryMock.Object, _loggerMock.Object, new HttpClient(new PassThroughHandler()));

            var (data, status) = await service.MakeHttpRequest<SampleDto>("default", "http://example.com", HttpMethod.Get);

            data.Should().BeNull();
            status.Should().Be("Operation Failed.");
        }

        [Fact]
        public async Task MakeHttpRequest_AddsHeadersAndToken()
        {
            var handler = new CapturingHandler();
            var client = new HttpClient(handler);
            _httpClientFactoryMock.Setup(x => x.CreateClient("secure")).Returns(client);

            var service = new HttpHelperServices(_httpServiceMock.Object, _httpClientFactoryMock.Object, _loggerMock.Object, new HttpClient(new PassThroughHandler()));

            var headers = new Dictionary<string, string> { { "X-Test", "123" } };
            await service.MakeHttpRequest<SampleDto>("secure", "http://example.com", HttpMethod.Get, null, headers, "token");

            handler.Request.Should().NotBeNull();
            handler.Request!.Headers.Authorization.Should().NotBeNull();
            handler.Request!.Headers.GetValues("X-Test").First().Should().Be("123");
        }

        // ---- SPEC9 §10 B: webhook delivery never logs the secret, the headers, the path or the query ----

        private const string _secret = "fake-secret-123";
        private const string _webhookUrl = "https://user:pw@hooks.example.com/l10n?token=abc";

        private static BlocksWebhook Webhook(string headerKey = "X-Hook-Secret", string secret = _secret) => new()
        {
            Url = _webhookUrl,
            ContentType = "application/json",
            BlocksWebhookSecret = new BlocksWebhookSecret { HeaderKey = headerKey, Secret = secret },
        };

        private (HttpHelperServices Service, RecordingLogger<HttpHelperServices> Logger) Webhooks(HttpMessageHandler handler)
        {
            var logger = new RecordingLogger<HttpHelperServices>();
            var client = new HttpClient(handler);
            _disposables.Add(client);
            return (new HttpHelperServices(_httpServiceMock.Object, _httpClientFactoryMock.Object, logger, client), logger);
        }

        private static string Joined(RecordingLogger<HttpHelperServices> logger) =>
            string.Join("\n", logger.Entries.Select(e => e.Message + " " + e.Exception));

        private static void AssertSafe(RecordingLogger<HttpHelperServices> logger, params string[] secrets)
        {
            var text = Joined(logger);
            foreach (var forbidden in new[] { _secret, "X-Hook-Secret", "/l10n", "token=abc", "user:pw" }.Concat(secrets))
            {
                text.Should().NotContain(forbidden);
            }

            text.Should().Contain("hooks.example.com");
        }

        [Fact]
        public async Task MakeHttpRequestForWebhook_Success_LogsHostAndStatusOnly_AndSendsTheSecretHeader()
        {
            using var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("receiver body " + _secret) });
            var (service, logger) = Webhooks(handler);

            var result = await service.MakeHttpRequestForWebhook(new { ok = true }, Webhook());

            result.Should().BeTrue();
            handler.Headers["X-Hook-Secret"].Should().Be(_secret);
            AssertSafe(logger, "receiver body");
            logger.Entries.Should().Contain(e => e.Level == LogLevel.Information
                && e.Message == "Webhook delivered. Host: hooks.example.com, StatusCode: 200");
            logger.Entries.Should().Contain(e => e.Message.StartsWith("Completed the HTTP request. Method: POST, Host: hooks.example.com, StatusCode: 200, ElapsedMs: "));
        }

        [Fact]
        public async Task MakeHttpRequestForWebhook_Non2xx_LogsFailureWithHostAndStatus_AndReturnsFalse()
        {
            using var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("oops") });
            var (service, logger) = Webhooks(handler);

            var result = await service.MakeHttpRequestForWebhook(new { ok = true }, Webhook());

            result.Should().BeFalse();
            handler.Headers["X-Hook-Secret"].Should().Be(_secret);
            AssertSafe(logger, "oops");
            logger.Entries.Should().Contain(e => e.Level == LogLevel.Error
                && e.Message == "Webhook delivery failed. Host: hooks.example.com, StatusCode: 500");
        }

        [Fact]
        public async Task MakeHttpRequestForWebhook_HandlerThrows_LogsTheExceptionArgumentWithHostOnly_AndReturnsFalse()
        {
            var thrown = new HttpRequestException("Connection refused (hooks.example.com:443)");
            using var handler = new RecordingHandler(_ => throw thrown);
            var (service, logger) = Webhooks(handler);

            var result = await service.MakeHttpRequestForWebhook(new { ok = true }, Webhook());

            result.Should().BeFalse();
            AssertSafe(logger);
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error)
                .Which.Should().Be((LogLevel.Error, "Webhook delivery failed. Host: hooks.example.com", (Exception?)thrown));
        }

        [Fact]
        public async Task MakeHttpRequestForWebhook_BrokenCircuit_IsLoggedRethrownAndCaught_AndReturnsFalse()
        {
            using var handler = new RecordingHandler(_ => throw new BrokenCircuitException("The circuit is now open."));
            var (service, logger) = Webhooks(handler);

            var result = await service.MakeHttpRequestForWebhook(new { ok = true }, Webhook());

            result.Should().BeFalse();
            AssertSafe(logger);
            logger.Entries.Should().Contain(e => e.Exception is BrokenCircuitException && e.Message.StartsWith("Circuit breaker open"));
            logger.Entries.Should().Contain(e => e.Exception is BrokenCircuitException && e.Message == "Webhook delivery failed. Host: hooks.example.com");
        }

        [Fact]
        public async Task MakeHttpRequestForWebhook_SecretThatAuthorizationsParserRejects_IsSentUnchanged_AndNeverLogged()
        {
            const string odd = "fake secret, with commas, and no scheme {}";
            // The old code path: Add parses Authorization and throws a FormatException that quotes the value.
            using (var probe = new HttpRequestMessage())
            {
                FluentActions.Invoking(() => probe.Headers.Add("Authorization", odd)).Should().Throw<FormatException>();
            }

            foreach (var status in new[] { HttpStatusCode.OK, HttpStatusCode.BadGateway })
            {
                using var handler = new RecordingHandler(_ => new HttpResponseMessage(status));
                var (service, logger) = Webhooks(handler);

                var result = await service.MakeHttpRequestForWebhook(new { ok = true }, Webhook("Authorization", odd));

                result.Should().Be(status == HttpStatusCode.OK);
                handler.Headers["Authorization"].Should().Be(odd);
                Joined(logger).Should().NotContain(odd).And.NotContain("fake secret").And.NotContain("/l10n").And.NotContain("token=abc");
            }
        }

        [Fact]
        public async Task MakeHttpRequestForWebhook_HeaderThatCannotBeAdded_LogsHostOnly_AndReturnsFalse()
        {
            using var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            var (service, logger) = Webhooks(handler);

            // Content-Type is a content header, so the request headers refuse it.
            var result = await service.MakeHttpRequestForWebhook(new { ok = true }, Webhook("Content-Type", _secret));

            result.Should().BeFalse();
            handler.Calls.Should().Be(0);
            Joined(logger).Should().NotContain(_secret).And.Contain("hooks.example.com");
        }

        [Fact]
        public void HttpHelperServices_SerializesNoResponseRequestOrException()
        {
            var source = File.ReadAllText(Path.Combine(RepoRoot(), "server", "src", "DomainServices", "Localization.DomainService",
                "Services", "HelperService", "HttpHelperServices.cs"));

            source.Should().NotContain("Serialize(response)").And.NotContain("Serialize(e)").And.NotContain("Serialize(requestResponse)")
                .And.NotContain("Serialize(ex)");
        }

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "server", "Blocks.slnx")))
            {
                dir = dir.Parent;
            }

            return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }

        [Fact]
        public async Task MakeRequestAsync_UsesInjectedHttpClient_AndLogsMethodHostStatusAndDuration()
        {
            var handler = new StubHttpMessageHandler(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent("ok")
            });

            var httpClient = new HttpClient(handler)
            {
                BaseAddress = new Uri("http://base")
            };
            var logger = new RecordingLogger<HttpHelperServices>();

            var service = new HttpHelperServices(_httpServiceMock.Object, _httpClientFactoryMock.Object, logger, httpClient);

            using var request = new HttpRequestMessage(HttpMethod.Get, "http://base/test?token=abc");
            var response = await service.MakeRequestAsync(request);

            response.Should().NotBeNull();
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            logger.Entries.Should().ContainSingle().Which.Message.Should()
                .StartWith("Completed the HTTP request. Method: GET, Host: base, StatusCode: 200, ElapsedMs: ")
                .And.NotContain("/test").And.NotContain("token");
        }

        /// <summary>Answers with <c>respond</c> and keeps the raw (unparsed) request header values it received.</summary>
        private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
        {
            public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
            public int Calls { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                foreach (var header in request.Headers.NonValidated)
                {
                    Headers[header.Key] = string.Join(",", header.Value);
                }

                return Task.FromResult(respond(request));
            }
        }

        private class SampleDto
        {
            public string? Value { get; set; }
        }

        private class StubHttpMessageHandler : HttpMessageHandler
        {
            private readonly HttpResponseMessage _response;

            public StubHttpMessageHandler(HttpResponseMessage response)
            {
                _response = response;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(_response);
            }
        }

        private class PassThroughHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }
        }

        private class CapturingHandler : HttpMessageHandler
        {
            public HttpRequestMessage? Request { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Request = request;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}")
                });
            }
        }
    }
}

