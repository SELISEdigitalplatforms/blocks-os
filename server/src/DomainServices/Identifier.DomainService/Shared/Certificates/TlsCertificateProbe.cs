using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Identifier.DomainService.Shared.Certificates
{
    /// <summary>
    /// Reads the certificate a public host serves on port 443. Only a TLS handshake: no HTTP request
    /// and no application data are ever sent.
    /// </summary>
    public interface ITlsCertificateProbe
    {
        /// <summary>
        /// Resolves <paramref name="host"/>, refuses it when any of its addresses is not public, then
        /// reads the served certificate from the first address. Never throws for an unreachable or
        /// misconfigured host: the failure comes back as <see cref="TlsProbeResult.Problem"/>.
        /// </summary>
        Task<TlsProbeResult> CheckAsync(string host, CancellationToken cancellationToken);
    }

    /// <summary>
    /// What one handshake found: either a <see cref="Problem"/> code, or the leaf certificate's facts.
    /// It is also the cached value, so it holds no certificate body and no address.
    /// </summary>
    public sealed class TlsProbeResult
    {
        /// <summary>One of the <see cref="CertificateProblems"/> probe failures, or null when a certificate was read.</summary>
        public string? Problem { get; init; }
        public DateTime? NotBefore { get; init; }
        public DateTime? NotAfter { get; init; }
        public string? Issuer { get; init; }

        /// <summary>The DNS names the certificate is issued for, at most <see cref="TlsCertificateProbe.MaxDnsNames"/>.</summary>
        public List<string> DnsNames { get; init; } = new();
        public SslPolicyErrors PolicyErrors { get; init; }

        /// <summary>When the check that produced these facts ran. Set by the service, kept in the cache.</summary>
        public DateTime CheckedAt { get; set; }

        public static TlsProbeResult Failure(string problem) => new() { Problem = problem };
    }

    public class TlsCertificateProbe : ITlsCertificateProbe
    {
        public const int HttpsPort = 443;
        public const int MaxDnsNames = 5;

        private const string OrganizationOid = "2.5.4.10";
        private const string CommonNameOid = "2.5.4.3";

        public async Task<TlsProbeResult> CheckAsync(string host, CancellationToken cancellationToken)
        {
            IPAddress[] addresses;
            try
            {
                addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return TlsProbeResult.Failure(CertificateProblems.Timeout);
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException)
            {
                return TlsProbeResult.Failure(CertificateProblems.Dns);
            }

            if (addresses.Length == 0)
            {
                return TlsProbeResult.Failure(CertificateProblems.Dns);
            }

            // Every address has to be public, not just the one used: a name that also points at an
            // internal address is refused outright, before any connection.
            if (!Array.TrueForAll(addresses, IsPublicAddress))
            {
                return TlsProbeResult.Failure(CertificateProblems.NotPublic);
            }

            return await ReadCertificateAsync(addresses[0], HttpsPort, host, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Connects to <paramref name="address"/> itself (no second lookup by name) and reads the leaf
        /// certificate offered for <paramref name="host"/> (SNI). Validation problems are recorded, not
        /// thrown; revocation is not checked. Public and virtual so tests can run the handshake against a
        /// local server and see that a refused host never reaches it.
        /// </summary>
        public virtual async Task<TlsProbeResult> ReadCertificateAsync(IPAddress address, int port, string host, CancellationToken cancellationToken)
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address, port, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return TlsProbeResult.Failure(CertificateProblems.Timeout);
            }
            catch (SocketException ex)
            {
                return TlsProbeResult.Failure(ex.SocketErrorCode == SocketError.TimedOut ? CertificateProblems.Timeout : CertificateProblems.Refused);
            }

            var served = new ServedCertificate();
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = host,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                // Records what is served, including an expired, self-signed or wrong-name certificate,
                // then lets normal validation decide: an untrusted handshake fails and nothing is sent.
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                {
                    if (certificate is X509Certificate2 full)
                    {
                        served.Facts = ReadFacts(full, errors);
                    }
                    else if (certificate is not null)
                    {
                        using var copy = new X509Certificate2(certificate);
                        served.Facts = ReadFacts(copy, errors);
                    }
                    return errors == SslPolicyErrors.None;
                },
            };

            using var stream = new NetworkStream(socket, ownsSocket: false);
            using var tls = new SslStream(stream, leaveInnerStreamOpen: false);
            try
            {
                await tls.AuthenticateAsClientAsync(options, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return TlsProbeResult.Failure(CertificateProblems.Timeout);
            }
            catch (Exception ex) when (ex is AuthenticationException or IOException or SocketException)
            {
                // A rejected certificate ends the handshake here, after its facts were recorded.
                return served.Facts ?? TlsProbeResult.Failure(CertificateProblems.HandshakeFailed);
            }

            return served.Facts ?? TlsProbeResult.Failure(CertificateProblems.HandshakeFailed);
        }

        /// <summary>The facts kept from a leaf certificate: validity, issuer, names and the validation result.</summary>
        public static TlsProbeResult ReadFacts(X509Certificate2 certificate, SslPolicyErrors errors) => new()
        {
            NotBefore = certificate.NotBefore.ToUniversalTime(),
            NotAfter = certificate.NotAfter.ToUniversalTime(),
            Issuer = IssuerOf(certificate.IssuerName),
            DnsNames = DnsNamesOf(certificate),
            PolicyErrors = errors,
        };

        /// <summary>The issuer's organisation (O=), else its common name (CN=), else null.</summary>
        public static string? IssuerOf(X500DistinguishedName issuer)
        {
            string? commonName = null;
            foreach (var part in issuer.EnumerateRelativeDistinguishedNames())
            {
                if (part.HasMultipleElements) continue;

                var type = part.GetSingleElementType().Value;
                if (type == OrganizationOid) return part.GetSingleElementValue();
                if (type == CommonNameOid) commonName ??= part.GetSingleElementValue();
            }
            return commonName;
        }

        /// <summary>The certificate's DNS subject alternative names (else its CN), the first <see cref="MaxDnsNames"/>.</summary>
        public static List<string> DnsNamesOf(X509Certificate2 certificate)
        {
            var names = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>()
                .SelectMany(extension => extension.EnumerateDnsNames())
                .Take(MaxDnsNames)
                .ToList();

            if (names.Count == 0)
            {
                var commonName = certificate.GetNameInfo(X509NameType.DnsName, forIssuer: false);
                if (!string.IsNullOrEmpty(commonName)) names.Add(commonName);
            }
            return names;
        }

        /// <summary>
        /// Whether a connection to <paramref name="address"/> may be opened: false for loopback,
        /// private, link-local, CGNAT, unspecified, multicast, broadcast, documentation and reserved
        /// ranges, in IPv4, IPv6 and IPv4-mapped IPv6 form.
        /// </summary>
        public static bool IsPublicAddress(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

            return address.AddressFamily switch
            {
                AddressFamily.InterNetwork => IsPublicIPv4(address.GetAddressBytes()),
                AddressFamily.InterNetworkV6 => IsPublicIPv6(address),
                _ => false,
            };
        }

        private sealed class ServedCertificate
        {
            public TlsProbeResult? Facts { get; set; }
        }

        private static bool IsPublicIPv4(byte[] b) => !(
            b[0] == 0                                        // 0.0.0.0/8 "this network", unspecified
            || b[0] == 10                                    // 10/8 private
            || (b[0] == 100 && (b[1] & 0xC0) == 64)          // 100.64/10 CGNAT
            || b[0] == 127                                   // 127/8 loopback
            || (b[0] == 169 && b[1] == 254)                  // 169.254/16 link-local (cloud metadata)
            || (b[0] == 172 && (b[1] & 0xF0) == 16)          // 172.16/12 private
            || (b[0] == 192 && b[1] == 0 && b[2] == 0)       // 192.0.0/24 IETF protocol assignments
            || (b[0] == 192 && b[1] == 0 && b[2] == 2)       // 192.0.2/24 documentation
            || (b[0] == 192 && b[1] == 88 && b[2] == 99)     // 192.88.99/24 6to4 relay (deprecated)
            || (b[0] == 192 && b[1] == 168)                  // 192.168/16 private
            || (b[0] == 198 && (b[1] & 0xFE) == 18)          // 198.18/15 benchmarking
            || (b[0] == 198 && b[1] == 51 && b[2] == 100)    // 198.51.100/24 documentation
            || (b[0] == 203 && b[1] == 0 && b[2] == 113)     // 203.0.113/24 documentation
            || b[0] >= 224);                                 // 224/4 multicast, 240/4 reserved, broadcast

        private static bool IsPublicIPv6(IPAddress address)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback)) return false;
            if (address.IsIPv6Multicast || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal) return false;

            var b = address.GetAddressBytes();

            // Only the global unicast block 2000::/3 is routable on the internet.
            if ((b[0] & 0xE0) != 0x20) return false;

            return !(
                (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)   // 2001:db8::/32 documentation
                || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00) // 2001::/32 Teredo (wraps an IPv4 address)
                || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && (b[3] & 0xF0) == 0x10) // 2001:10::/28 ORCHID
                || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && (b[3] & 0xF0) == 0x20) // 2001:20::/28 ORCHIDv2
                || (b[0] == 0x20 && b[1] == 0x02)                                 // 2002::/16 6to4 (wraps an IPv4 address)
                || (b[0] == 0x3F && b[1] == 0xFF && (b[2] & 0xF0) == 0x00));      // 3fff::/20 documentation
        }
    }
}
