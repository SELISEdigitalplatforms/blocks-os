using Api.Controllers.Logic;
using FluentAssertions;
using Mail.DomainService.Ses;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using System.Text;

namespace Api.Tests.Logic.Ses
{
    /// <summary>
    /// The old MailBoxSyncService processor cases, on the moved processor. It now takes the body (the controller reads
    /// it) and answers a <see cref="SnsProcessResult"/>; a message must pass <see cref="ISnsMessageValidator"/> before
    /// anything is fetched or recorded (the signature itself is covered by <c>SesTests</c>). The subscription case confirms
    /// through the processor's named client, and its URL is an amazonaws.com one (others are refused by the validator).
    /// </summary>
    public class SnsEventProcessorTests
    {
        private readonly Mock<IHttpClientFactory> _mockHttpClientFactory;
        private readonly Mock<ISesOutgoingMailRecorder> _mockRecorder;
        private readonly Mock<ISnsMessageValidator> _mockValidator;
        private readonly Mock<ILogger<SnsEventProcessor>> _mockLogger;
        private readonly SnsEventProcessor _processor;

        public SnsEventProcessorTests()
        {
            _mockHttpClientFactory = new Mock<IHttpClientFactory>();
            _mockRecorder = new Mock<ISesOutgoingMailRecorder>();
            _mockValidator = new Mock<ISnsMessageValidator>();
            _mockValidator.Setup(v => v.ValidateAsync(It.IsAny<SnsEnvelope>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _mockLogger = new Mock<ILogger<SnsEventProcessor>>();
            _processor = new SnsEventProcessor(
                _mockHttpClientFactory.Object,
                _mockValidator.Object,
                _mockRecorder.Object,
                _mockLogger.Object);
        }

        private void VerifyLogged(LogLevel level, string text) =>
            _mockLogger.Verify(
                x => x.Log(
                    level,
                    It.IsAny<EventId>(),
                    It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains(text)),
                    It.IsAny<Exception>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
                Times.Once);

        private sealed class OkHandler : HttpMessageHandler
        {
            public List<Uri> Requests { get; } = [];

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add(request.RequestUri!);
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
            }
        }

        [Fact]
        public async Task ProcessAsync_ShouldLogWarning_WhenBodyIsEmpty()
        {
            (await _processor.ProcessAsync("")).Should().Be(SnsProcessResult.Ignored);

            VerifyLogged(LogLevel.Warning, "empty body");
        }

        [Fact]
        public async Task ProcessAsync_ShouldConfirmSubscription_WhenTypeIsSubscriptionConfirmation()
        {
            var snsMessage = """
                {
                    "Type": "SubscriptionConfirmation",
                    "SubscribeURL": "https://sns.eu-west-1.amazonaws.com/?Action=ConfirmSubscription&Token=t"
                }
                """;
            var handler = new OkHandler();
            _mockHttpClientFactory.Setup(f => f.CreateClient(SnsEventProcessor.HttpClientName)).Returns(new HttpClient(handler));

            (await _processor.ProcessAsync(snsMessage)).Should().Be(SnsProcessResult.Processed);

            VerifyLogged(LogLevel.Information, "Confirming SNS subscription");
            handler.Requests.Should().Equal(new Uri("https://sns.eu-west-1.amazonaws.com/?Action=ConfirmSubscription&Token=t"));
        }

        [Fact]
        public async Task ProcessAsync_ShouldProcessNotification_WhenTypeIsNotification()
        {
            var sesEventJson = """
                {
                    "mail": {
                        "headers": [
                            { "name": "X-Tenant-Id", "value": "tenant-123" }
                        ]
                    }
                }
                """;
            var snsMessage = $$"""
                {
                    "Type": "Notification",
                    "Message": {{System.Text.Json.JsonSerializer.Serialize(sesEventJson)}}
                }
                """;

            (await _processor.ProcessAsync(snsMessage)).Should().Be(SnsProcessResult.Processed);

            _mockRecorder.Verify(s => s.RecordAsync(It.IsAny<SesEventNotification>(), "tenant-123"), Times.Once);
        }

        [Fact]
        public async Task ProcessAsync_ShouldLogWarning_WhenUnknownMessageType()
        {
            (await _processor.ProcessAsync("""{ "Type": "UnknownType" }""")).Should().Be(SnsProcessResult.Ignored);

            VerifyLogged(LogLevel.Warning, "Unknown SNS message type");
        }

        [Fact]
        public async Task ProcessAsync_ShouldReturn_WhenTypeIsMissing()
        {
            (await _processor.ProcessAsync("{}")).Should().Be(SnsProcessResult.Ignored);

            _mockRecorder.Verify(s => s.RecordAsync(It.IsAny<SesEventNotification>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task ProcessAsync_ShouldLogWarning_WhenNotificationMessageEmpty()
        {
            (await _processor.ProcessAsync("""{ "Type": "Notification", "Message": "" }""")).Should().Be(SnsProcessResult.Ignored);

            VerifyLogged(LogLevel.Warning, "SNS Notification message is empty");
        }

        [Fact]
        public async Task ProcessAsync_ShouldNotCallService_WhenNotificationJsonInvalid()
        {
            var snsMessage = "{ \"Type\": \"Notification\", \"Message\": " + System.Text.Json.JsonSerializer.Serialize("{ invalid }") + " }";

            await _processor.ProcessAsync(snsMessage);

            _mockRecorder.Verify(s => s.RecordAsync(It.IsAny<SesEventNotification>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task ProcessAsync_ShouldNotCallService_WhenTenantIdMissing()
        {
            var sesEventJson = """{ "mail": { "headers": [] } }""";
            var snsMessage = $$"""{ "Type": "Notification", "Message": {{System.Text.Json.JsonSerializer.Serialize(sesEventJson)}} }""";

            await _processor.ProcessAsync(snsMessage);

            _mockRecorder.Verify(s => s.RecordAsync(It.IsAny<SesEventNotification>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task ProcessAsync_RejectsWhatTheValidatorRefuses_WithoutFetchingOrRecording()
        {
            _mockValidator.Setup(v => v.ValidateAsync(It.IsAny<SnsEnvelope>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

            (await _processor.ProcessAsync("""{ "Type": "SubscriptionConfirmation", "SubscribeURL": "https://sns.x.amazonaws.com/" }"""))
                .Should().Be(SnsProcessResult.Rejected);

            _mockHttpClientFactory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Never);
            _mockRecorder.VerifyNoOtherCalls();
        }
    }

    /// <summary>
    /// A certificate that cannot be fetched is "could not check", not "refused": the real validator and certificate
    /// source run over a faulty handler, and the processor answers Unavailable (503) and writes nothing.
    /// </summary>
    public class SesCertificateUnavailableTests
    {
        private const string CertUrl = "https://sns.eu-west-1.amazonaws.com/SimpleNotificationService-0000000000000000000000.pem";

        private sealed class FaultyHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
        {
            public int Calls { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                return Task.FromResult(respond());
            }
        }

        private sealed class ManualTime : TimeProvider
        {
            private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => _now;

            public void Advance(TimeSpan by) => _now += by;
        }

        private sealed class ThrowingHandler(Exception exception) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromException<HttpResponseMessage>(exception);
        }

        private static (SnsEventProcessor Processor, Mock<ISesOutgoingMailRecorder> Recorder) Build(HttpMessageHandler handler)
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
            var validator = new SnsMessageValidator(new HttpSnsCertificateSource(factory.Object), Mock.Of<ILogger<SnsMessageValidator>>());
            var recorder = new Mock<ISesOutgoingMailRecorder>();
            return (new SnsEventProcessor(factory.Object, validator, recorder.Object, Mock.Of<ILogger<SnsEventProcessor>>()), recorder);
        }

        private static string SignedLookingNotification() => System.Text.Json.JsonSerializer.Serialize(new
        {
            Type = "Notification",
            MessageId = "m",
            TopicArn = "arn",
            Timestamp = "ts",
            Message = "{}",
            SignatureVersion = "2",
            Signature = Convert.ToBase64String(new byte[256]),
            SigningCertURL = CertUrl,
        });

        [Fact]
        public async Task A_certificate_endpoint_answering_500_is_unavailable_and_nothing_is_written()
        {
            var (processor, recorder) = Build(new FaultyHandler(() => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)));

            (await processor.ProcessAsync(SignedLookingNotification())).Should().Be(SnsProcessResult.Unavailable);

            recorder.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task A_certificate_fetch_throwing_HttpRequestException_is_unavailable_and_nothing_is_written()
        {
            var (processor, recorder) = Build(new ThrowingHandler(new HttpRequestException("dns")));

            (await processor.ProcessAsync(SignedLookingNotification())).Should().Be(SnsProcessResult.Unavailable);

            recorder.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task A_certificate_fetch_timing_out_is_unavailable_and_nothing_is_written()
        {
            var (processor, recorder) = Build(new ThrowingHandler(new TaskCanceledException("timeout", new TimeoutException())));

            (await processor.ProcessAsync(SignedLookingNotification())).Should().Be(SnsProcessResult.Unavailable);

            recorder.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task A_bad_signature_is_still_rejected_not_unavailable()
        {
            var (processor, _) = Build(new FaultyHandler(() => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("not a certificate") }));
            var body = SignedLookingNotification().Replace(CertUrl, "https://attacker.test/x.pem", StringComparison.Ordinal);

            (await processor.ProcessAsync(body)).Should().Be(SnsProcessResult.Rejected);
        }

        [Fact]
        public async Task A_failed_fetch_is_remembered_for_a_minute_so_repeated_posts_make_one_outbound_call()
        {
            var handler = new FaultyHandler(() => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
            var time = new ManualTime();
            var source = new HttpSnsCertificateSource(factory.Object, time);

            await source.Invoking(s => s.GetAsync(new Uri(CertUrl), default)).Should().ThrowAsync<SnsCertificateUnavailableException>();
            await source.Invoking(s => s.GetAsync(new Uri(CertUrl), default)).Should().ThrowAsync<SnsCertificateUnavailableException>();
            handler.Calls.Should().Be(1, "the second post is answered from the negative cache");

            time.Advance(TimeSpan.FromSeconds(61));
            await source.Invoking(s => s.GetAsync(new Uri(CertUrl), default)).Should().ThrowAsync<SnsCertificateUnavailableException>();
            handler.Calls.Should().Be(2, "after a minute it tries again");
        }
    }

    public class SesEventsControllerTests
    {
        private static SesEventsController Controller(Mock<ISnsEventProcessor> processor, string body)
        {
            var context = new DefaultHttpContext();
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            return new SesEventsController(processor.Object) { ControllerContext = new ControllerContext { HttpContext = context } };
        }

        [Fact]
        public async Task Receive_ShouldReturnOk_WhenProcessingSucceeds()
        {
            var processor = new Mock<ISnsEventProcessor>();
            processor.Setup(p => p.ProcessAsync("body", It.IsAny<CancellationToken>())).ReturnsAsync(SnsProcessResult.Processed);

            var result = await Controller(processor, "body").Receive();

            result.Should().BeOfType<OkResult>();
            processor.Verify(p => p.ProcessAsync("body", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Receive_ShouldReturnBadRequest_WhenTheMessageIsRejected()
        {
            var processor = new Mock<ISnsEventProcessor>();
            processor.Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(SnsProcessResult.Rejected);

            var result = await Controller(processor, "forged").Receive();

            result.Should().BeOfType<BadRequestResult>();
        }

        [Fact]
        public async Task Receive_ShouldReturn503_WhenTheCertificateCouldNotBeFetched_SoSnsRetries()
        {
            var processor = new Mock<ISnsEventProcessor>();
            processor.Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(SnsProcessResult.Unavailable);

            var result = await Controller(processor, "genuine").Receive();

            result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        }
    }
}
