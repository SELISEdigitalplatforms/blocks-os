using System.Net;
using System.Net.Sockets;
using System.Text;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Configuration.DomainService.Webhooks;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Scheduler.DomainService.Repositories;
using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Tests
{
    /// <summary>A guard that answers from a table, so no test needs DNS.</summary>
    internal static class TestWebhookGuard
    {
        public static ScheduleWebhookGuard Create(Func<IPAddress, bool>? isPublic = null) => new(new TableResolver(), isPublic);

        private sealed class TableResolver : IWebhookDnsResolver
        {
            public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) => host switch
            {
                "webhook.example.com" => Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34")]),
                "internal.test" => Task.FromResult<IPAddress[]>([IPAddress.Parse("10.1.2.3")]),
                "mixed.test" => Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34"), IPAddress.Loopback]),
                "slow.test" => Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith<IPAddress[]>(_ => throw new OperationCanceledException(), TaskScheduler.Default),
                _ => throw new SocketException((int)SocketError.HostNotFound),
            };
        }
    }

    /// <summary>Schedule webhooks reach public addresses only: at the save, at the send and on a redirect.</summary>
    public class ScheduleWebhookGuardTests
    {
        [Theory]
        [InlineData("https://webhook.example.com/hook", true)]
        [InlineData("http://webhook.example.com:8080/hook?k=1", true)]
        [InlineData("https://93.184.216.34/hook", true)]
        [InlineData("https://unknown.test/hook", true)] // cannot be resolved now: checked again at the send
        [InlineData("https://slow.test/hook", true)]
        [InlineData("http://internal.test/hook", false)]
        [InlineData("http://mixed.test/hook", false)]
        [InlineData("http://127.0.0.1:5000/hook", false)]
        [InlineData("http://2130706433/hook", false)]
        [InlineData("http://0.0.0.0/hook", false)]
        [InlineData("http://10.0.0.5/hook", false)]
        [InlineData("http://169.254.169.254/hook", false)]
        [InlineData("http://[::1]/hook", false)]
        [InlineData("http://[::ffff:127.0.0.1]/hook", false)]
        [InlineData("ftp://webhook.example.com/hook", false)]
        [InlineData("webhook.example.com/hook", false)]
        public async Task IsUrlAllowed_PublicHttpOnly(string url, bool allowed) =>
            (await TestWebhookGuard.Create().IsUrlAllowedAsync(url)).Should().Be(allowed);

        [Fact]
        public async Task Localhost_IsRefused_WithTheRealResolver() =>
            (await new ScheduleWebhookGuard().IsUrlAllowedAsync("http://localhost:5000/hook")).Should().BeFalse();

        [Fact]
        public async Task Publish_StoredScheduleWithoutAPublicAddress_SendsNothingAndRecordsWhy()
        {
            await using var receiver = new Receiver(IPAddress.Loopback, "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

            var row = await PublishAsync($"http://127.0.0.1:{receiver.Port}/hook", new ScheduleWebhookGuard());

            row.Response!["Status"].Should().Be(422);
            row.Response["Body"].Should().Be(ScheduleWebhookGuard.NotAllowedMessage);
            receiver.Connections.Should().Be(0);
        }

        [Fact]
        public async Task Publish_AllowedAddress_IsDelivered()
        {
            await using var receiver = new Receiver(IPAddress.Loopback, "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");

            var row = await PublishAsync($"http://127.0.0.1:{receiver.Port}/hook", TestWebhookGuard.Create(IPAddress.Loopback.Equals));

            row.Response!["Status"].Should().Be(200);
            receiver.Connections.Should().Be(1);
        }

        [Fact]
        public async Task Publish_RedirectToAnAddressThatIsNotPublic_IsNotFollowed()
        {
            // Only 127.0.0.1 counts as public here, so the hop to 10.1.2.3 is the one refused.
            await using var receiver = new Receiver(
                IPAddress.Loopback, "HTTP/1.1 302 Found\r\nLocation: http://internal.test/x\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

            var row = await PublishAsync($"http://127.0.0.1:{receiver.Port}/hook", TestWebhookGuard.Create(IPAddress.Loopback.Equals));

            receiver.Connections.Should().Be(1);
            row.Response!["Status"].Should().Be(422);
        }

        private static async Task<ScheduleExecution> PublishAsync(string url, ScheduleWebhookGuard guard)
        {
            var schedule = new Schedule
            {
                ItemId = "sched-1",
                IsActive = true,
                Kind = ScheduleKind.Application,
                TriggerType = ScheduleTriggerType.Webhook,
                Payload = "{}",
                CronExpression = "0 9 * * *",
                Webhook = new WebhookConfiguration { Url = url, Method = "POST" },
            };
            var repository = new Mock<IScheduleRepository>();
            repository.Setup(r => r.IsTenantActiveAsync("tenant-1")).ReturnsAsync(true);
            repository.Setup(r => r.GetByIdAsync("sched-1", "tenant-1")).ReturnsAsync(schedule);
            var recorded = new List<ScheduleExecution>();
            var recorder = new Mock<IScheduleExecutionRecorder>();
            recorder.Setup(r => r.RecordAsync(It.IsAny<ScheduleExecution>())).Callback<ScheduleExecution>(recorded.Add).Returns(Task.CompletedTask);

            using var service = new SchedulePublisherService(
                Mock.Of<ILogger<SchedulePublisherService>>(), repository.Object, Mock.Of<IMessageClient>(), Mock.Of<ITenants>(), recorder.Object, webhookGuard: guard);
            await service.Publish("sched-1", "tenant-1");
            return recorded.Should().ContainSingle().Subject;
        }

        /// <summary>A local HTTP receiver that gives every connection the same answer.</summary>
        private sealed class Receiver : IAsyncDisposable
        {
            private readonly TcpListener _listener;
            private readonly Task _loop;
            private int _connections;

            public Receiver(IPAddress address, string answer)
            {
                _listener = new TcpListener(address, 0);
                _listener.Start();
                _loop = Task.Run(async () =>
                {
                    try
                    {
                        while (true)
                        {
                            using var client = await _listener.AcceptTcpClientAsync();
                            Interlocked.Increment(ref _connections);
                            var stream = client.GetStream();
                            _ = await stream.ReadAsync(new byte[4096]);
                            await stream.WriteAsync(Encoding.ASCII.GetBytes(answer));
                        }
                    }
                    catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
                    {
                        // The listener was stopped.
                    }
                });
            }

            public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
            public int Connections => Volatile.Read(ref _connections);

            public async ValueTask DisposeAsync()
            {
                _listener.Stop();
                await _loop;
            }
        }
    }
}
