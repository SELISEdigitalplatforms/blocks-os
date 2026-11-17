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
    }
}
