using FluentAssertions;
using Mail.DomainService.Ses;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Api.Tests.Logic.Ses
{
    /// <summary>
    /// <c>Ses:AllowedTopicArns</c>: the SNS signature proves only that AWS SNS sent a message, and any AWS account can
    /// subscribe the receiver to its own topic. With an allow-list, a message from another topic is refused (400) before
    /// its certificate is fetched, a subscription is confirmed or anything is recorded. Empty or unset: every topic, as the
    /// old receiver.
    /// </summary>
    public class SnsTopicAllowListTests
    {
        private const string Allowed = "arn:aws:sns:eu-west-1:111111111111:ses-events";
        private const string Foreign = "arn:aws:sns:eu-west-1:999999999999:attacker";

        private readonly Mock<ISnsMessageValidator> _validator = new();
        private readonly Mock<ISesOutgoingMailRecorder> _recorder = new();
        private readonly Mock<IHttpClientFactory> _httpClients = new();

        public SnsTopicAllowListTests()
        {
            _validator.Setup(v => v.ValidateAsync(It.IsAny<SnsEnvelope>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _httpClients.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(new OkHandler()));
        }

        private SnsEventProcessor Processor(params (string Key, string? Value)[] settings)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
                .Build();
            return new SnsEventProcessor(_httpClients.Object, _validator.Object, _recorder.Object, NullLogger<SnsEventProcessor>.Instance, configuration);
        }

        private static string Notification(string topicArn) => $$$"""
            {
              "Type": "Notification",
              "TopicArn": "{{{topicArn}}}",
              "Message": "{\"eventType\":\"Delivery\",\"mail\":{\"messageId\":\"m-1\",\"headers\":[{\"name\":\"X-Tenant-Id\",\"value\":\"tenant-1\"}]}}"
            }
            """;

        private static string Subscription(string topicArn) => $$$"""
            {
              "Type": "SubscriptionConfirmation",
              "TopicArn": "{{{topicArn}}}",
              "SubscribeURL": "https://sns.eu-west-1.amazonaws.com/?Action=ConfirmSubscription&Token=t"
            }
            """;

        [Fact]
        public async Task A_notification_from_a_topic_not_on_the_list_is_rejected_before_anything_is_checked_or_recorded()
        {
            var processor = Processor(("Ses:AllowedTopicArns:0", Allowed));

            (await processor.ProcessAsync(Notification(Foreign))).Should().Be(SnsProcessResult.Rejected);

            _validator.Verify(v => v.ValidateAsync(It.IsAny<SnsEnvelope>(), It.IsAny<CancellationToken>()), Times.Never);
            _recorder.Verify(r => r.RecordAsync(It.IsAny<SesEventNotification>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task A_subscription_for_a_topic_not_on_the_list_is_not_confirmed()
        {
            var processor = Processor(("Ses:AllowedTopicArns:0", Allowed));

            (await processor.ProcessAsync(Subscription(Foreign))).Should().Be(SnsProcessResult.Rejected);

            _httpClients.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData("Ses:AllowedTopicArns:0")]
        [InlineData("Ses:AllowedTopicArns")] // one value, or several separated by commas
        public async Task A_topic_on_the_list_is_processed(string key)
        {
            var processor = Processor((key, Allowed), ("Ses:AllowedTopicArns:1", "arn:aws:sns:us-east-1:111111111111:other"));

            (await processor.ProcessAsync(Notification(Allowed))).Should().Be(SnsProcessResult.Processed);
            (await processor.ProcessAsync(Subscription(Allowed))).Should().Be(SnsProcessResult.Processed);

            _recorder.Verify(r => r.RecordAsync(It.IsAny<SesEventNotification>(), "tenant-1"), Times.Once);
        }

        [Fact]
        public async Task A_comma_separated_value_lists_several_topics()
        {
            var processor = Processor(("Ses:AllowedTopicArns", $"arn:aws:sns:us-east-1:1:x, {Allowed}"));

            (await processor.ProcessAsync(Notification(Allowed))).Should().Be(SnsProcessResult.Processed);
            (await processor.ProcessAsync(Notification(Foreign))).Should().Be(SnsProcessResult.Rejected);
        }

        [Fact]
        public async Task An_empty_or_missing_list_allows_every_topic_as_before()
        {
            (await Processor().ProcessAsync(Notification(Foreign))).Should().Be(SnsProcessResult.Processed);
            (await Processor(("Ses:AllowedTopicArns", "")).ProcessAsync(Notification(Foreign))).Should().Be(SnsProcessResult.Processed);
        }

        private sealed class OkHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }
}
