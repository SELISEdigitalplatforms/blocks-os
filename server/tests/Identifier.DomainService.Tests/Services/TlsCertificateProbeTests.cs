using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Identifier.DomainService.Shared.Certificates;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>
    /// Spec #340 §6.3: the address filter, the handshake that only reads the served certificate, and
    /// the facts kept from it. The handshake runs against a local TLS server on loopback.
    /// </summary>
    public class TlsCertificateProbeTests
    {
        // ─── Address filter (C2, E5) ──────────────────────────────────────────────

        [Theory]
        [InlineData("0.0.0.0")]
        [InlineData("0.1.2.3")]
        [InlineData("10.0.0.5")]
        [InlineData("100.64.0.1")]
        [InlineData("100.127.255.254")]
        [InlineData("127.0.0.1")]
        [InlineData("169.254.169.254")]
        [InlineData("172.16.0.1")]
        [InlineData("172.31.255.255")]
        [InlineData("192.0.0.8")]
        [InlineData("192.0.2.10")]
        [InlineData("192.88.99.1")]
        [InlineData("192.168.1.1")]
        [InlineData("198.18.0.1")]
        [InlineData("198.19.255.255")]
        [InlineData("198.51.100.7")]
        [InlineData("203.0.113.9")]
        [InlineData("224.0.0.1")]
        [InlineData("239.255.255.250")]
        [InlineData("240.0.0.1")]
        [InlineData("255.255.255.255")]
        [InlineData("::")]
        [InlineData("::1")]
        [InlineData("fc00::1")]
        [InlineData("fd12:3456::1")]
        [InlineData("fe80::1")]
        [InlineData("fec0::1")]
        [InlineData("ff02::1")]
        [InlineData("2001:db8::1")]
        [InlineData("2001::1")]
        [InlineData("2001:10::1")]
        [InlineData("2001:20::1")]
        [InlineData("2002:a00:5::1")]
        [InlineData("3fff::1")]
        [InlineData("64:ff9b::a00:5")]
        [InlineData("::a00:5")]
        [InlineData("::ffff:10.0.0.5")]
        [InlineData("::ffff:127.0.0.1")]
        [InlineData("::ffff:169.254.169.254")]
        public void IsPublicAddress_RefusesEveryNonPublicRange(string address) =>
            TlsCertificateProbe.IsPublicAddress(IPAddress.Parse(address)).Should().BeFalse();

        [Theory]
        [InlineData("8.8.8.8")]
        [InlineData("1.1.1.1")]
        [InlineData("100.63.255.255")]
        [InlineData("100.128.0.1")]
        [InlineData("172.15.255.255")]
        [InlineData("172.32.0.1")]
        [InlineData("192.0.1.1")]
        [InlineData("198.20.0.1")]
        [InlineData("223.255.255.254")]
        [InlineData("2606:4700:4700::1111")]
        [InlineData("2a00:1450:4001::200e")]
        [InlineData("::ffff:8.8.8.8")]
        public void IsPublicAddress_AllowsPublicAddresses(string address) =>
            TlsCertificateProbe.IsPublicAddress(IPAddress.Parse(address)).Should().BeTrue();

        [Theory]
        [InlineData("localhost")]
        [InlineData("10.0.0.5")]
        [InlineData("169.254.169.254")]
        [InlineData("::1")]
        public async Task CheckAsync_NonPublicResolution_OpensNoConnection(string host)
        {
            var probe = new CountingProbe();

            var result = await probe.CheckAsync(host, CancellationToken.None);

            result.Problem.Should().Be("not_public");
            result.NotAfter.Should().BeNull();
            probe.Connections.Should().Be(0);
        }

        [Fact]
        public async Task CheckAsync_CancelledResolution_IsATimeout()
        {
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();

            var result = await new TlsCertificateProbe().CheckAsync("example.com", cancelled.Token);

            result.Problem.Should().Be("timeout");
        }

        // ─── Handshake (§6.3 steps 2–4) ──────────────────────────────────────────

        [Fact]
        public async Task ReadCertificateAsync_ReadsAnUntrustedCertificate_WithoutThrowing()
        {
            using var certificate = SelfSigned("CN=localhost, O=Test Issuer", "localhost", "www.localhost");
            await using var server = await TlsServer.StartAsync(certificate);

            var result = await new TlsCertificateProbe().ReadCertificateAsync(IPAddress.Loopback, server.Port, "localhost", CancellationToken.None);

            result.Problem.Should().BeNull();
            result.Issuer.Should().Be("Test Issuer");
            result.DnsNames.Should().Equal("localhost", "www.localhost");
            result.NotAfter.Should().BeCloseTo(certificate.NotAfter.ToUniversalTime(), TimeSpan.FromSeconds(1));
            result.NotAfter!.Value.Kind.Should().Be(DateTimeKind.Utc);
            result.NotBefore.Should().BeCloseTo(certificate.NotBefore.ToUniversalTime(), TimeSpan.FromSeconds(1));
            result.PolicyErrors.Should().HaveFlag(SslPolicyErrors.RemoteCertificateChainErrors);
            result.PolicyErrors.Should().NotHaveFlag(SslPolicyErrors.RemoteCertificateNameMismatch);
            server.ReceivedApplicationData.Should().BeFalse();
        }

        [Fact]
        public async Task ReadCertificateAsync_SendsTheHostAsSni_AndRecordsANameMismatch()
        {
            using var certificate = SelfSigned("CN=other.example", "other.example");
            await using var server = await TlsServer.StartAsync(certificate);

            var result = await new TlsCertificateProbe().ReadCertificateAsync(IPAddress.Loopback, server.Port, "app.example.com", CancellationToken.None);

            server.RequestedHost.Should().Be("app.example.com");
            result.PolicyErrors.Should().HaveFlag(SslPolicyErrors.RemoteCertificateNameMismatch);
            result.DnsNames.Should().Equal("other.example");
        }

        [Fact]
        public async Task ReadCertificateAsync_NothingListening_IsRefused()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            var result = await new TlsCertificateProbe().ReadCertificateAsync(IPAddress.Loopback, port, "localhost", CancellationToken.None);

            result.Problem.Should().Be("refused");
        }

        [Fact]
        public async Task ReadCertificateAsync_ServerClosesWithoutACertificate_IsHandshakeFailed()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var accepting = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                client.Client.Shutdown(SocketShutdown.Both);
            });

            var result = await new TlsCertificateProbe().ReadCertificateAsync(IPAddress.Loopback, port, "localhost", CancellationToken.None);
            await accepting;
            listener.Stop();

            result.Problem.Should().Be("handshake_failed");
        }

        [Fact]
        public async Task ReadCertificateAsync_Cancelled_IsATimeout()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

            // Accepted by the backlog but never answered: the handshake waits until the token fires.
            var result = await new TlsCertificateProbe().ReadCertificateAsync(IPAddress.Loopback, port, "localhost", timeout.Token);
            listener.Stop();

            result.Problem.Should().Be("timeout");
        }

        // ─── Facts (issuer, names) ───────────────────────────────────────────────

        [Theory]
        [InlineData("CN=R11, O=Let's Encrypt, C=US", "Let's Encrypt")]
        [InlineData("CN=Only Common Name", "Only Common Name")]
        [InlineData("C=US, L=Nowhere", null)]
        public void IssuerOf_PrefersOrganisation_ThenCommonName(string issuer, string? expected) =>
            TlsCertificateProbe.IssuerOf(new X500DistinguishedName(issuer)).Should().Be(expected);

        [Fact]
        public void DnsNamesOf_KeepsTheFirstFive()
        {
            using var certificate = SelfSigned("CN=a.example", "a.example", "b.example", "c.example", "d.example", "e.example", "f.example", "g.example");

            TlsCertificateProbe.DnsNamesOf(certificate).Should().Equal("a.example", "b.example", "c.example", "d.example", "e.example");
        }

        [Fact]
        public void DnsNamesOf_WithoutSubjectAlternativeNames_UsesTheCommonName()
        {
            using var certificate = SelfSigned("CN=legacy.example");

            TlsCertificateProbe.DnsNamesOf(certificate).Should().Equal("legacy.example");
        }

        private static X509Certificate2 SelfSigned(string subject, params string[] dnsNames)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            if (dnsNames.Length > 0)
            {
                var san = new SubjectAlternativeNameBuilder();
                foreach (var name in dnsNames) san.AddDnsName(name);
                request.CertificateExtensions.Add(san.Build());
            }
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

            using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            // Re-imported so the private key is usable by the TLS server on every platform.
            return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
        }

        /// <summary>Counts handshakes instead of making them.</summary>
        private sealed class CountingProbe : TlsCertificateProbe
        {
            public int Connections { get; private set; }

            public override Task<TlsProbeResult> ReadCertificateAsync(IPAddress address, int port, string host, CancellationToken cancellationToken)
            {
                Connections++;
                return Task.FromResult(TlsProbeResult.Failure("refused"));
            }
        }

        /// <summary>A one-connection TLS server on loopback that serves <c>certificate</c> and records the SNI name.</summary>
        private sealed class TlsServer : IAsyncDisposable
        {
            private readonly TcpListener _listener;
            private readonly Task _serving;

            public int Port { get; }
            public string? RequestedHost { get; private set; }
            public bool ReceivedApplicationData { get; private set; }

            private TlsServer(X509Certificate2 certificate)
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _serving = Task.Run(async () =>
                {
                    try
                    {
                        using var client = await _listener.AcceptTcpClientAsync();
                        await using var tls = new SslStream(client.GetStream());
                        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                        {
                            ServerCertificateSelectionCallback = (_, name) =>
                            {
                                RequestedHost = name;
                                return certificate;
                            },
                        });
                        var buffer = new byte[16];
                        ReceivedApplicationData = await tls.ReadAsync(buffer) > 0;
                    }
                    catch (Exception ex) when (ex is System.IO.IOException or System.Security.Authentication.AuthenticationException or SocketException or ObjectDisposedException)
                    {
                        // The probe rejects the untrusted certificate or closes after the handshake.
                    }
                });
            }

            public static Task<TlsServer> StartAsync(X509Certificate2 certificate) => Task.FromResult(new TlsServer(certificate));

            public async ValueTask DisposeAsync()
            {
                await _serving.WaitAsync(TimeSpan.FromSeconds(10));
                _listener.Stop();
            }
        }
    }
}
