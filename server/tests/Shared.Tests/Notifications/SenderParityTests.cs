using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Shared.Tests.Notifications;

/// <summary>
/// Phase 5, Task 18: the one <see cref="IBuiltInNotificationSender"/> is the union of the os, data and logic senders.
/// Each call shape must publish the same notification as the sender it replaced; the expected values below were taken
/// from the three old senders (os: <c>Blocks.DataAccess.Notifications</c>, data: <c>Blocks.Notifications</c>, logic:
/// <c>DataAccess.InternalService.Notifications</c>).
/// </summary>
public class SenderParityTests
{
    // Copied from the old os BuiltInNotificationNames (Blocks.DataAccess.Notifications) and logic's
    // (DataAccess.InternalService.Notifications): the names are seeded in every tenant and must not change.
    private static readonly string[] OsNames =
    [
        "os-data-migration-failed", "os-project-setup-failed", "os-project-member-removed", "os-project-ownership-transferred",
        "os-project-access-changed", "os-custom-domain-status", "os-email-template-copy-finished", "os-email-template-delete-finished",
    ];

    private static readonly string[] LogicNames =
    [
        "logic-workflow-run-failed", "logic-scheduled-trigger-dropped", "logic-function-build-finished", "logic-function-run-failed",
        "logic-mail-send-failed", "logic-schedule-registration-failed", "logic-function-changed-by-other",
    ];

    // New in story #258 (no old sender): the export and import jobs every area shares.
    private static readonly string[] TransferNames = ["export-finished", "import-finished"];

    private readonly List<NotificationRequest> _published = [];

    private BuiltInNotificationSender Sender()
    {
        var publisher = new Mock<INotificationPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<NotificationRequest>())).Callback<NotificationRequest>(_published.Add);
        return new BuiltInNotificationSender(
            publisher.Object, NullLogger<BuiltInNotificationSender>.Instance, new ConfigurationBuilder().Build());
    }

    private static List<string> ConstNames() =>
        typeof(BuiltInNotificationNames).GetFields().Select(f => (string)f.GetRawConstantValue()!).ToList();

    [Fact]
    public void The_names_are_the_union_of_os_and_logic_with_no_name_changed()
    {
        ConstNames().Should().BeEquivalentTo(OsNames.Concat(LogicNames).Concat(TransferNames));
    }

    [Theory]
    [MemberData(nameof(Os))]
    public async Task The_os_call_shape_publishes_what_the_os_sender_did(string name)
    {
        using var ctx = new BlocksTestContext(tenantId: "project-1", userId: "root-admin", impersonated: true, originalTenantId: "portal-root");

        var queued = await Sender().SendAsync(new BuiltInNotification
        {
            ConfigurationName = name,
            Event = "an-event",
            Title = "A title",
            Description = "short text",
            IsSuccess = false,
            Ids = new Dictionary<string, string?> { ["projectGroupId"] = "g-1", ["missing"] = null },
            UserIds = ["u-1", "u-1", " "],
        });

        queued.Should().BeTrue();
        var request = _published.Single();
        request.Name.Should().Be(name);
        request.TenantId.Should().Be("portal-root", "an impersonating console user sends in the root tenant");
        request.OrganizationId.Should().BeNull();
        request.NamedUserIds.Should().Equal("u-1", "root-admin");
        request.ResponseKey.Should().Be(name);
        request.ResponseValue.Should().Be("an-event");
        using var payload = JsonDocument.Parse((string)request.Payload!);
        payload.RootElement.GetProperty("event").GetString().Should().Be("an-event");
        payload.RootElement.GetProperty("isSuccess").GetBoolean().Should().BeFalse();
        payload.RootElement.GetProperty("projectGroupId").GetString().Should().Be("g-1");
        payload.RootElement.TryGetProperty("missing", out _).Should().BeFalse();
        payload.RootElement.TryGetProperty("occurredAt", out _).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(Logic))]
    public async Task The_logic_call_shape_publishes_what_the_logic_sender_did(string name)
    {
        using var ctx = new BlocksTestContext(tenantId: "tenant-1", organizationId: "org-1");

        var queued = await Sender().SendAsync(
            "tenant-1", name, ["u1", "u1", " "],
            new BuiltInNotificationPayload("TestEvent", "Title", new string('x', 300), IsSuccess: true,
                Ids: new Dictionary<string, string?> { ["functionId"] = "fn-1" }));

        queued.Should().BeTrue();
        var request = _published.Single();
        request.Name.Should().Be(name);
        request.TenantId.Should().Be("tenant-1");
        request.OrganizationId.Should().Be("org-1", "the context's organization, as the context is of the same tenant");
        request.NamedUserIds.Should().Equal("u1");
        request.ResponseKey.Should().Be(name);
        request.ResponseValue.Should().Be("True");
        using var payload = JsonDocument.Parse((string)request.Payload!);
        payload.RootElement.GetProperty("event").GetString().Should().Be("TestEvent");
        payload.RootElement.GetProperty("description").GetString().Should().HaveLength(200);
        payload.RootElement.GetProperty("isSuccess").GetBoolean().Should().BeTrue();
        payload.RootElement.GetProperty("functionId").GetString().Should().Be("fn-1");
        payload.RootElement.TryGetProperty("occurredAt", out _).Should().BeTrue();
    }

    [Fact]
    public async Task The_logic_call_shape_skips_a_send_with_no_recipient_and_the_admin_form_sends_with_none()
    {
        var sender = Sender();
        var payload = new BuiltInNotificationPayload("E", "T", "D");

        (await sender.SendAsync("tenant-1", "logic-workflow-run-failed", null, payload)).Should().BeFalse();
        _published.Should().BeEmpty();

        (await sender.SendToTenantAdminsAsync("tenant-1", "logic-workflow-run-failed", payload)).Should().BeTrue();
        _published.Single().NamedUserIds.Should().BeEmpty();
        _published.Single().ResponseValue.Should().Be("Sent");
    }

    [Fact]
    public async Task The_data_call_shape_publishes_what_the_data_sender_did()
    {
        using var ctx = new BlocksTestContext(tenantId: "tenant-1", userId: "root-admin", impersonated: true, organizationId: "org-1");

        var queued = await Sender().SendAsync(new BuiltInPayloadNotification(
            "tenant-1", "data-test", ["user-1"], new { @event = "data-test", title = "t" },
            ResponseKey: "k", ResponseValue: "v"));

        queued.Should().BeTrue();
        var request = _published.Single();
        request.Name.Should().Be("data-test");
        request.TenantId.Should().Be("tenant-1");
        request.OrganizationId.Should().Be("org-1");
        request.NamedUserIds.Should().Equal("user-1", "root-admin");
        request.ResponseKey.Should().Be("k");
        request.ResponseValue.Should().Be("v");
    }

    [Fact]
    public void One_registration_gives_every_host_the_one_sender()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<INotificationPublisher>());
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddBuiltInNotificationSender();
        services.AddBuiltInNotificationSender();

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IBuiltInNotificationSender>().Should().BeOfType<BuiltInNotificationSender>()
            .And.BeSameAs(provider.GetRequiredService<IBuiltInNotificationSender>());
        services.Count(d => d.ServiceType == typeof(IBuiltInNotificationSender)).Should().Be(1);
    }

    private static BuiltInNotificationSender SenderOnHungRedis(List<NotificationRequest> sent)
    {
        var db = new Mock<StackExchange.Redis.IDatabase>();
        db.Setup(d => d.StringSetAsync(It.IsAny<StackExchange.Redis.RedisKey>(), It.IsAny<StackExchange.Redis.RedisValue>(),
                It.IsAny<TimeSpan?>(), It.IsAny<StackExchange.Redis.When>()))
            .Returns(new TaskCompletionSource<bool>().Task);
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(db.Object);
        var publisher = new Mock<INotificationPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<NotificationRequest>())).Callback<NotificationRequest>(sent.Add);
        return new BuiltInNotificationSender(publisher.Object, NullLogger<BuiltInNotificationSender>.Instance, new ConfigurationBuilder().Build(), cache.Object);
    }

    [Fact]
    public async Task A_cancelled_send_returns_false_and_never_throws()
    {
        var sent = new List<NotificationRequest>();
        var sender = SenderOnHungRedis(sent);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var queued = await sender.SendAsync("t1", "logic-function-run-failed", ["u"], new BuiltInNotificationPayload("E", "T", "D"), "key", cts.Token);

        queued.Should().BeFalse();
        sent.Should().BeEmpty();
    }

    [Fact]
    public async Task A_hung_Redis_is_waited_for_at_most_a_second_and_the_send_goes_ahead()
    {
        var sent = new List<NotificationRequest>();
        var sender = SenderOnHungRedis(sent);
        var started = DateTime.UtcNow;

        var queued = await sender.SendToTenantAdminsAsync("t1", "logic-function-run-failed", new BuiltInNotificationPayload("E", "T", "D"), "key");

        queued.Should().BeTrue("a Redis that does not answer fails open");
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(3));
    }

    public static IEnumerable<object[]> Os() => OsNames.Select(n => new object[] { n });

    public static IEnumerable<object[]> Logic() => LogicNames.Select(n => new object[] { n });
}
