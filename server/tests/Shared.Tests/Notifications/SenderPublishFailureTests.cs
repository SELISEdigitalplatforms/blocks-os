using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;

namespace Shared.Tests.Notifications;

/// <summary>
/// A built-in notification is best effort: when the Genesis publisher throws, every call shape (os, data and logic)
/// returns to its caller and logs a Warning, as os's old sender did. The old data and logic senders relied on the
/// publisher never throwing; the merged sender guarantees it.
/// </summary>
public class SenderPublishFailureTests
{
    private sealed class ListLogger : ILogger<BuiltInNotificationSender>
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, exception));
    }

    private readonly ListLogger _logger = new();
    private readonly InvalidOperationException _failure = new("publisher down");

    private BuiltInNotificationSender Sender()
    {
        var publisher = new Mock<INotificationPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<NotificationRequest>())).Throws(_failure);
        return new BuiltInNotificationSender(publisher.Object, _logger, new ConfigurationBuilder().Build());
    }

    private void ShouldHaveLoggedTheFailure() =>
        _logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && ReferenceEquals(e.Exception, _failure));

    [Fact]
    public async Task Os_form_returns_false_and_logs()
    {
        using var ctx = new BlocksTestContext(tenantId: "t1", userId: "u1");

        var act = () => Sender().SendAsync(new BuiltInNotification
        {
            ConfigurationName = "os-project-setup-failed", Event = "E", Title = "T", TenantId = "t1",
        });

        (await act.Should().NotThrowAsync()).Which.Should().BeFalse();
        ShouldHaveLoggedTheFailure();
    }

    [Fact]
    public async Task Data_form_returns_false_and_logs()
    {
        using var ctx = new BlocksTestContext(tenantId: "t1", userId: "u1");

        var act = () => Sender().SendAsync(new BuiltInPayloadNotification("t1", "data-schema-changed", ["u1"], new { a = 1 }));

        (await act.Should().NotThrowAsync()).Which.Should().BeFalse();
        ShouldHaveLoggedTheFailure();
    }

    [Fact]
    public async Task Logic_form_to_named_users_returns_false_and_logs()
    {
        var act = () => Sender().SendAsync("t1", "logic-function-run-failed", ["u1"], new BuiltInNotificationPayload("E", "T", "D"));

        (await act.Should().NotThrowAsync()).Which.Should().BeFalse();
        ShouldHaveLoggedTheFailure();
    }

    [Fact]
    public async Task Logic_form_to_tenant_admins_returns_false_and_logs()
    {
        var act = () => Sender().SendToTenantAdminsAsync("t1", "logic-function-run-failed", new BuiltInNotificationPayload("E", "T", "D"));

        (await act.Should().NotThrowAsync()).Which.Should().BeFalse();
        ShouldHaveLoggedTheFailure();
    }
}
