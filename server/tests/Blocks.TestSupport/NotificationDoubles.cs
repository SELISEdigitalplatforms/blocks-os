using Blocks.Notifications;
using Blocks.Notifications;
using Blocks.Genesis.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Blocks.TestSupport;

/// <summary>Records every notification instead of sending it.</summary>
public sealed class RecordingSender : IBuiltInNotificationSender
{
    private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<BuiltInNotification> Sent { get; } = [];

    public Task FirstSend => _first.Task;

    public Task<bool> SendAsync(BuiltInNotification notification, CancellationToken cancellationToken = default)
    {
        lock (Sent) Sent.Add(notification);
        _first.TrySetResult();
        return Task.FromResult(true);
    }

    /// <summary>Sends made in the data and logic forms: (configuration name, named users).</summary>
    public List<(string Name, IReadOnlyCollection<string> Users)> SentOtherForms { get; } = [];

    public Task<bool> SendAsync(BuiltInPayloadNotification notification)
    {
        lock (SentOtherForms) SentOtherForms.Add((notification.ConfigurationName, notification.UserIds.ToList()));
        return Task.FromResult(true);
    }

    public Task<bool> SendAsync(string tenantId, string configurationName, IReadOnlyCollection<string>? userIds,
        BuiltInNotificationPayload payload, string? throttleKey = null, CancellationToken cancellationToken = default)
    {
        lock (SentOtherForms) SentOtherForms.Add((configurationName, userIds?.ToList() ?? []));
        return Task.FromResult(true);
    }

    public Task<bool> SendToTenantAdminsAsync(string tenantId, string configurationName, BuiltInNotificationPayload payload,
        string? throttleKey = null, CancellationToken cancellationToken = default)
    {
        lock (SentOtherForms) SentOtherForms.Add((configurationName, []));
        return Task.FromResult(true);
    }

    public BuiltInNotification Single(string configurationName) =>
        Sent.Should().ContainSingle(n => n.ConfigurationName == configurationName).Subject;

    public static List<string> Recipients(BuiltInNotification notification) =>
        notification.UserIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!).Distinct().ToList();
}

/// <summary>A real sender whose publisher always fails: proves an action survives a broken publisher end to end.</summary>
public static class FailingNotifier
{
    public static BuiltInNotificationSender Sender()
    {
        var publisher = new Mock<INotificationPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<NotificationRequest>())).Throws(new InvalidOperationException("down"));
        return new BuiltInNotificationSender(publisher.Object, NullLogger<BuiltInNotificationSender>.Instance);
    }
}
