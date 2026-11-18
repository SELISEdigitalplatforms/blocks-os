using Blocks.Genesis.Notifications;
using Blocks.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shared.Tests.Distributed;

namespace Shared.Tests.Notifications;

/// <summary>The throttle of the merged sender holds across processes: two senders, two Redis connections, one window.</summary>
[Collection(RedisCollection.Name)]
public class SenderThrottleTests(RedisFixture redis)
{
    private static readonly BuiltInNotificationPayload Payload = new("E", "T", "D");

    private static (BuiltInNotificationSender Sender, List<NotificationRequest> Sent) Process(RedisNode node, int seconds = 300)
    {
        var sent = new List<NotificationRequest>();
        var publisher = new Mock<INotificationPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<NotificationRequest>())).Callback<NotificationRequest>(sent.Add);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [BuiltInNotificationSender.ThrottleSecondsSetting] = seconds.ToString() })
            .Build();
        return (new BuiltInNotificationSender(publisher.Object, NullLogger<BuiltInNotificationSender>.Instance, config, node.Cache), sent);
    }

    [Fact]
    public async Task The_same_alert_is_sent_once_across_two_processes()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var (first, sentFirst) = Process(a);
        var (second, sentSecond) = Process(b);
        var key = Guid.NewGuid().ToString();

        var r1 = await first.SendAsync("t1", "logic-function-run-failed", ["u"], Payload, key);
        var r2 = await second.SendAsync("t1", "logic-function-run-failed", ["u"], Payload, key);

        r1.Should().BeTrue();
        r2.Should().BeFalse("the other process already sent it inside the window");
        (sentFirst.Count + sentSecond.Count).Should().Be(1);

        (await second.SendAsync("t1", "logic-function-run-failed", ["u"], Payload, key + "-other")).Should().BeTrue();
    }

    [Fact]
    public async Task The_alert_is_sent_again_when_the_window_has_passed()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var (first, _) = Process(a, seconds: 1);
        var (second, _) = Process(b, seconds: 1);
        var key = Guid.NewGuid().ToString();

        (await first.SendAsync("t1", "logic-mail-send-failed", ["u"], Payload, key)).Should().BeTrue();
        (await second.SendAsync("t1", "logic-mail-send-failed", ["u"], Payload, key)).Should().BeFalse();
        await Task.Delay(TimeSpan.FromMilliseconds(1300));
        (await second.SendAsync("t1", "logic-mail-send-failed", ["u"], Payload, key)).Should().BeTrue();
    }

    [Fact]
    public async Task A_Redis_outage_does_not_stop_a_notification()
    {
        await using var down = await RedisNode.ConnectToClosedPortAsync();
        var (sender, sent) = Process(down);

        (await sender.SendAsync("t1", "logic-workflow-run-failed", ["u"], Payload, "k")).Should().BeTrue();
        sent.Should().ContainSingle();
    }
}
