using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Monitor;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Monitor.DomainService.Monitor.Models;
using Monitor.DomainService.Monitor.MonitorIncidentService;
using Monitor.DomainService.Monitor.Services;
using Monitor.DomainService.Shared.Services;
using Monitor.DomainService.Shared.Utilities;
using Moq;

namespace Monitor.DomainService.Tests.Shared
{
    public class MonitorOutboundGuardTests
    {
        // ---------- address rule ----------

        [Theory]
        [InlineData("0.0.0.0")]
        [InlineData("10.0.0.1")]
        [InlineData("100.64.0.1")]
        [InlineData("127.0.0.1")]
        [InlineData("168.63.129.16")]
        [InlineData("169.254.169.254")]
        [InlineData("172.16.0.1")]
        [InlineData("172.31.255.255")]
        [InlineData("192.168.1.1")]
        [InlineData("224.0.0.1")]
        [InlineData("255.255.255.255")]
        [InlineData("::")]
        [InlineData("::1")]
        [InlineData("fe80::1")]
        [InlineData("fd12:3456::1")]
        [InlineData("ff02::1")]
        [InlineData("::ffff:127.0.0.1")]
        [InlineData("::ffff:169.254.169.254")]
        [InlineData("::ffff:168.63.129.16")]
        [InlineData("64:ff9b::a9fe:a9fe")]
        [InlineData("2002:7f00:1::1")]
        public void IsBlockedAddress_BlocksInternalAddresses(string address) =>
            MonitorOutboundGuard.IsBlockedAddress(IPAddress.Parse(address)).Should().BeTrue();

        [Theory]
        [InlineData("8.8.8.8")]
        [InlineData("168.63.129.15")]
        [InlineData("168.63.129.17")]
        [InlineData("172.15.255.255")]
        [InlineData("172.32.0.1")]
        [InlineData("100.128.0.1")]
        [InlineData("2606:4700::1111")]
        [InlineData("2603:1061:14:150::1")]
        [InlineData("2001:4860:4860::8888")]
        [InlineData("::ffff:8.8.8.8")]
        [InlineData("64:ff9b::808:808")]
        public void IsBlockedAddress_AllowsPublicAddresses(string address) =>
            MonitorOutboundGuard.IsBlockedAddress(IPAddress.Parse(address)).Should().BeFalse();

        [Fact]
        public void IsBlockedAddress_Null_IsBlocked() => MonitorOutboundGuard.IsBlockedAddress(null).Should().BeTrue();

        // ---------- URL rule at save ----------

        [Fact]
        public async Task IsPublicDomainUrl_PublicDomain_IsAllowed() =>
            (await TestMonitorGuard.ResolvingTo("8.8.8.8").IsPublicDomainUrlAsync("https://example.com:8443/health")).Should().BeTrue();

        [Fact]
        public async Task IsPublicDomainUrl_OnePrivateAddressAmongPublicOnes_IsRefused() =>
            (await TestMonitorGuard.ResolvingTo("8.8.8.8", "10.0.0.1").IsPublicDomainUrlAsync("https://example.com")).Should().BeFalse();

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("ftp://example.com")]
        [InlineData("http://0x7f000001/")]
        [InlineData("http://api.localhost/")]
        [InlineData("http://printer.local/")]
        [InlineData("http://vm.internal./")]
        public async Task IsPublicDomainUrl_NotAPublicDomain_IsRefusedWithoutDns(string? url)
        {
            var guard = new MonitorOutboundGuard((_, _) => throw new InvalidOperationException("DNS must not be asked"), _ => false);

            (await guard.IsPublicDomainUrlAsync(url)).Should().BeFalse();
        }

        // ---------- the check client, as the hosts register it ----------

        [Fact]
        public async Task Ping_WithTheRealRegistration_NeverReachesALoopbackServer()
        {
            using var server = new LoopbackServer();
            var (ping, incidents) = BuildPing(guard: null);

            var log = await ping.MonitorPingAsync(new MonitorConfiguration { ItemId = "m1", Url = server.Url("/secret") });

            server.Paths.Should().BeEmpty("the monitor client must not connect to a loopback address");
            log.StatusCode.Should().Be(0);
            log.ResponseMessage.Should().Be("Unreachable");
            incidents.Verify(i => i.HandleIncidentAsync(It.IsAny<MonitorConfiguration>(), log), Times.Once);
        }

        [Fact]
        public async Task Ping_PublicHostThatAnswers_IsUp()
        {
            using var server = new LoopbackServer();
            var (ping, _) = BuildPing(LoopbackCountsAsPublic(_ => IPAddress.Loopback));

            var log = await ping.MonitorPingAsync(new MonitorConfiguration { ItemId = "m1", Url = server.Url("/ok", "site.test") });

            log.StatusCode.Should().Be(200);
            server.Paths.Should().Equal("/ok");
        }

        [Fact]
        public async Task Ping_RedirectToAPublicHost_IsFollowed()
        {
            using var server = new LoopbackServer();
            server.RedirectTo = server.Url("/landed", "www.site.test");
            var (ping, _) = BuildPing(LoopbackCountsAsPublic(_ => IPAddress.Loopback));

            var log = await ping.MonitorPingAsync(new MonitorConfiguration { ItemId = "m1", Url = server.Url("/redirect", "site.test") });

            log.StatusCode.Should().Be(200);
            server.Paths.Should().Equal("/redirect", "/landed");
        }

        [Theory]
        [InlineData("http://169.254.169.254/metadata/instance")]
        [InlineData("http://internal.test/")]
        public async Task Ping_RedirectToAnInternalAddress_IsRefused(string target)
        {
            using var server = new LoopbackServer { RedirectTo = target };
            var (ping, _) = BuildPing(LoopbackCountsAsPublic(
                host => host == "internal.test" ? IPAddress.Parse("10.0.0.5") : IPAddress.Loopback));

            var log = await ping.MonitorPingAsync(new MonitorConfiguration { ItemId = "m1", Url = server.Url("/redirect", "site.test") });

            server.Paths.Should().Equal("/redirect");
            log.StatusCode.Should().Be(0);
        }

        [Fact]
        public async Task Ping_DnsThatTurnsPrivateAfterTheSave_IsRefused()
        {
            var calls = 0;
            var guard = new MonitorOutboundGuard(
                (_, _) => Task.FromResult(new[] { IPAddress.Parse(Interlocked.Increment(ref calls) == 1 ? "8.8.8.8" : "127.0.0.1") }),
                MonitorOutboundGuard.IsBlockedAddress);
            using var server = new LoopbackServer();
            var url = server.Url("/secret", "rebind.test");
            (await guard.IsPublicDomainUrlAsync(url)).Should().BeTrue();
            var (ping, _) = BuildPing(guard);

            var log = await ping.MonitorPingAsync(new MonitorConfiguration { ItemId = "m1", Url = url });

            server.Paths.Should().BeEmpty();
            log.StatusCode.Should().Be(0);
        }

        [Fact]
        public void OtherClients_AreNotGuarded()
        {
            // Alert notifications use the same helper with "NotificationClient" and may call an in-cluster address.
            using var provider = Services(new MonitorOutboundGuard()).BuildServiceProvider();

            Primary(provider, MonitorOutboundGuard.HttpClientName).Should().BeOfType<SocketsHttpHandler>()
                .Which.ConnectCallback.Should().NotBeNull();
            (Primary(provider, "NotificationClient") as SocketsHttpHandler)?.ConnectCallback.Should().BeNull();
        }

        private static HttpMessageHandler Primary(IServiceProvider provider, string name)
        {
            var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);
            while (handler is DelegatingHandler { InnerHandler: { } inner })
                handler = inner;
            return handler;
        }

        /// <summary>The real address rule, except that the test server's loopback address counts as public.</summary>
        private static MonitorOutboundGuard LoopbackCountsAsPublic(Func<string, IPAddress> resolve) =>
            new((host, _) => Task.FromResult(new[] { resolve(host) }),
                address => !address.Equals(IPAddress.Loopback) && MonitorOutboundGuard.IsBlockedAddress(address));

        private static ServiceCollection Services(IMonitorOutboundGuard? guard)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMonitorServices();
            if (guard is not null)
                services.AddSingleton(guard);
            return services;
        }

        private static (MonitorPingService Ping, Mock<IMonitorIncidentService> Incidents) BuildPing(IMonitorOutboundGuard? guard)
        {
            var factory = Services(guard).BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
            var http = new HttpHelperServices(Mock.Of<IHttpService>(), factory, NullLogger<HttpHelperServices>.Instance);
            var incidents = new Mock<IMonitorIncidentService>();
            return (new MonitorPingService(Mock.Of<IMonitorConfigurationRepoService>(), http, Mock.Of<IMonitorQueueManager>(),
                incidents.Object, NullLogger<MonitorPingService>.Instance), incidents);
        }

        /// <summary>A minimal HTTP server on 127.0.0.1 that records the paths it was asked for (any Host header).</summary>
        private sealed class LoopbackServer : IDisposable
        {
            private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
            private readonly ConcurrentQueue<string> _paths = new();

            public LoopbackServer()
            {
                _listener.Start();
                _ = ServeAsync();
            }

            public string? RedirectTo { get; set; }

            public IReadOnlyList<string> Paths => _paths.ToArray();

            public string Url(string path, string host = "127.0.0.1") => $"http://{host}:{((IPEndPoint)_listener.LocalEndpoint).Port}{path}";

            public void Dispose() => _listener.Stop();

            private async Task ServeAsync()
            {
                try
                {
                    while (true)
                    {
                        using var client = await _listener.AcceptTcpClientAsync();
                        using var reader = new System.IO.StreamReader(client.GetStream());
                        var path = (await reader.ReadLineAsync())!.Split(' ')[1];
                        while (!string.IsNullOrEmpty(await reader.ReadLineAsync()))
                        {
                            // skip the headers
                        }

                        _paths.Enqueue(path);
                        var head = path == "/redirect" ? $"302 Found\r\nLocation: {RedirectTo}" : "200 OK";
                        await client.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes(
                            $"HTTP/1.1 {head}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                    }
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                {
                    // the test is over
                }
            }
        }
    }
}
