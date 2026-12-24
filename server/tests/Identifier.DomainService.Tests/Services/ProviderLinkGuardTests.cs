using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Configuration.DomainService.Webhooks;
using FluentAssertions;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>Answers from a table, so no test needs DNS.</summary>
    internal sealed class TableDnsResolver : IWebhookDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) => host switch
        {
            "example.com" or "cdn.example.com" => Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34")]),
            "internal.test" => Task.FromResult<IPAddress[]>([IPAddress.Parse("10.1.2.3")]),
            "mixed.test" => Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34"), IPAddress.Loopback]),
            "empty.test" => Task.FromResult<IPAddress[]>([]),
            "outage.test" => throw new SocketException((int)SocketError.TryAgain),
            _ => throw new SocketException((int)SocketError.HostNotFound),
        };
    }

    public class ProviderLinkGuardTests
    {
        [Theory]
        [InlineData("https://cdn.example.com/certificates/a.crt", true)]
        [InlineData("http://cdn.example.com:8080/jwks.json?k=1", true)]
        [InlineData("https://93.184.216.34/jwks.json", true)]
        [InlineData("https://outage.test/jwks.json", true)]
        [InlineData("https://unknown.test/jwks.json", false)]
        [InlineData("https://empty.test/jwks.json", false)]
        [InlineData("http://internal.test/jwks.json", false)]
        [InlineData("http://mixed.test/jwks.json", false)]
        [InlineData("http://127.0.0.1:5000/jwks.json", false)]
        [InlineData("http://2130706433/jwks.json", false)]
        [InlineData("http://169.254.169.254/jwks.json", false)]
        [InlineData("http://[::1]/jwks.json", false)]
        [InlineData("http://[::ffff:127.0.0.1]/jwks.json", false)]
        [InlineData("file:///etc/hosts", false)]
        [InlineData("/etc/hosts", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public async Task IsUrlAllowed_PublicHttpOnly(string? url, bool allowed) =>
            (await new ProviderLinkGuard(new TableDnsResolver()).IsUrlAllowedAsync(url)).Should().Be(allowed);

        [Fact]
        public async Task RegisteredClient_DoesNotConnectToAnAddressThatIsNotPublic()
        {
            using var receiver = new Receiver("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            var services = new ServiceCollection();
            services.AddApplicationServices();
            await using var provider = services.BuildServiceProvider();
            using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(ProviderLinkGuard.HttpClientName);

            var read = () => client.GetByteArrayAsync(receiver.Url);

            await read.Should().ThrowAsync<Exception>();
            receiver.Connections.Should().Be(0);
            client.Timeout.Should().Be(ProviderLinkGuard.Timeout);
            client.MaxResponseContentBufferSize.Should().Be(ProviderLinkGuard.MaxCertificateBytes);
        }

        [Fact]
        public async Task Handler_ReadsAnAllowedAddress()
        {
            using var receiver = new Receiver("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
            using var client = LoopbackOnlyClient();

            (await client.GetStringAsync(receiver.Url)).Should().Be("ok");
        }

        [Fact]
        public async Task Handler_DoesNotFollowARedirectToAnAddressThatIsNotPublic()
        {
            using var receiver = new Receiver(
                "HTTP/1.1 302 Found\r\nLocation: http://internal.test/x\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            using var client = LoopbackOnlyClient();

            var read = () => client.GetStringAsync(receiver.Url);

            var error = await read.Should().ThrowAsync<Exception>();
            error.Which.GetBaseException().Should().BeOfType<WebhookAddressRejectedException>();
            receiver.Connections.Should().Be(1);
        }

        // Only 127.0.0.1 counts as public here, so a local receiver can answer.
        private static HttpClient LoopbackOnlyClient() =>
            new(new ProviderLinkGuard(new TableDnsResolver(), IPAddress.Loopback.Equals).CreateHandler());

        /// <summary>A local HTTP receiver that gives every connection the same answer.</summary>
        private sealed class Receiver : IDisposable
        {
            private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
            private int _connections;

            public Receiver(string answer)
            {
                _listener.Start();
                _ = AnswerAsync(answer);
            }

            public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/key";

            public int Connections => Volatile.Read(ref _connections);

            public void Dispose() => _listener.Dispose();

            private async Task AnswerAsync(string answer)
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
            }
        }
    }
}
