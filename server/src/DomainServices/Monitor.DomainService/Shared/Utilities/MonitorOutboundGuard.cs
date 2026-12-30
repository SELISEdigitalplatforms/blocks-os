using System.Net;
using System.Net.Sockets;

namespace Monitor.DomainService.Shared.Utilities
{
    /// <summary>A monitor may not call this destination: it is not a public address.</summary>
    public sealed class MonitorOutboundBlockedException : Exception
    {
        public MonitorOutboundBlockedException()
            : base("The monitored host does not resolve to public addresses only.")
        {
        }

        public MonitorOutboundBlockedException(string message)
            : base(message)
        {
        }

        public MonitorOutboundBlockedException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }

    /// <summary>
    /// Outbound rules of monitor checks: public destinations only, no host is exempt. Two layers:
    /// <list type="number">
    /// <item><see cref="IsPublicDomainUrlAsync"/> when a monitor URL is set: gives the user an early answer.</item>
    /// <item><see cref="ConnectAsync"/> as the check client's <see cref="SocketsHttpHandler.ConnectCallback"/>:
    /// resolves again and connects to the checked addresses only. This one is the protection: it covers DNS that
    /// changed after the save, every redirect hop, and monitors written to the database by other services.</item>
    /// </list>
    /// </summary>
    public interface IMonitorOutboundGuard
    {
        /// <summary>
        /// True when <paramref name="url"/> is http(s), names a domain (not an IP address or an internal name), and
        /// every address the domain resolves to is public. An unknown domain is false too.
        /// </summary>
        Task<bool> IsPublicDomainUrlAsync(string? url, CancellationToken cancellationToken = default);

        /// <summary>The connect callback: resolves, checks every address, then connects to a checked address.</summary>
        ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken);
    }

    /// <inheritdoc cref="IMonitorOutboundGuard"/>
    public sealed class MonitorOutboundGuard : IMonitorOutboundGuard
    {
        /// <summary>Name of the guarded <see cref="HttpClient"/> that runs the monitor checks.</summary>
        public const string HttpClientName = "MonitorClient";

        /// <summary>Redirect hops a check follows.</summary>
        public const int MaxRedirects = 5;

        /// <summary>How long a save waits for DNS.</summary>
        internal static readonly TimeSpan SaveDnsTimeout = TimeSpan.FromSeconds(5);

        private static readonly string[] _internalSuffixes = [".localhost", ".local", ".internal"];

        private static readonly IPNetwork[] _blockedNetworks =
        [
            IPNetwork.Parse("0.0.0.0/8"),          // unspecified, "this network"
            IPNetwork.Parse("10.0.0.0/8"),         // private
            IPNetwork.Parse("100.64.0.0/10"),      // carrier-grade NAT
            IPNetwork.Parse("127.0.0.0/8"),        // loopback
            IPNetwork.Parse("168.63.129.16/32"),   // Azure WireServer: looks public, answers only inside Azure
            IPNetwork.Parse("169.254.0.0/16"),     // link-local, cloud metadata (169.254.169.254)
            IPNetwork.Parse("172.16.0.0/12"),      // private
            IPNetwork.Parse("192.0.0.0/24"),       // IETF protocol assignments
            IPNetwork.Parse("192.0.2.0/24"),       // documentation
            IPNetwork.Parse("192.88.99.0/24"),     // 6to4 relay
            IPNetwork.Parse("192.168.0.0/16"),     // private
            IPNetwork.Parse("198.18.0.0/15"),      // benchmarking
            IPNetwork.Parse("198.51.100.0/24"),    // documentation
            IPNetwork.Parse("203.0.113.0/24"),     // documentation
            IPNetwork.Parse("224.0.0.0/3"),        // multicast, reserved, broadcast
            IPNetwork.Parse("::/96"),              // unspecified, loopback, IPv4-compatible
            IPNetwork.Parse("64:ff9b:1::/48"),     // local-use NAT64
            IPNetwork.Parse("100::/64"),           // discard
            IPNetwork.Parse("2001::/23"),          // IETF protocol assignments, Teredo
            IPNetwork.Parse("2001:db8::/32"),      // documentation
            IPNetwork.Parse("2002::/16"),          // 6to4
            IPNetwork.Parse("fc00::/7"),           // unique local
            IPNetwork.Parse("fe80::/10"),          // link-local
            IPNetwork.Parse("fec0::/10"),          // site-local
            IPNetwork.Parse("ff00::/8"),           // multicast
        ];

        /// <summary>NAT64: the last four bytes are the IPv4 address that is really called.</summary>
        private static readonly IPNetwork _nat64 = IPNetwork.Parse("64:ff9b::/96");

        private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
        private readonly Func<IPAddress, bool> _isBlocked;

        public MonitorOutboundGuard()
            : this(Dns.GetHostAddressesAsync, IsBlockedAddress)
        {
        }

        /// <summary>Test seam: a host resolver and the address rule.</summary>
        public MonitorOutboundGuard(
            Func<string, CancellationToken, Task<IPAddress[]>> resolve,
            Func<IPAddress, bool> isBlocked)
        {
            _resolve = resolve;
            _isBlocked = isBlocked;
        }

        /// <summary>
        /// The primary handler of <see cref="HttpClientName"/>. No ambient proxy: the callback would then check the
        /// proxy's address, not the monitored host's.
        /// </summary>
        public static SocketsHttpHandler CreatePrimaryHandler(IMonitorOutboundGuard guard)
        {
            ArgumentNullException.ThrowIfNull(guard);
            return new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = MaxRedirects,
                UseProxy = false,
                ConnectCallback = guard.ConnectAsync,
            };
        }

        public async Task<bool> IsPublicDomainUrlAsync(string? url, CancellationToken cancellationToken = default)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || !IsPublicDomainName(uri))
            {
                return false;
            }

            try
            {
                await ResolveCheckedAsync(uri.IdnHost, cancellationToken).WaitAsync(SaveDnsTimeout, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is MonitorOutboundBlockedException or SocketException or ArgumentException or TimeoutException)
            {
                return false;
            }
        }

        public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            var endpoint = context.DnsEndPoint;
            var addresses = await ResolveCheckedAsync(endpoint.Host, cancellationToken).ConfigureAwait(false);

            // Connect to the checked addresses only. Handing the name to the socket would resolve it again.
            SocketException? last = null;
            foreach (var address in addresses)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (SocketException ex)
                {
                    socket.Dispose();
                    last = ex;
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }

            throw last ?? new SocketException((int)SocketError.HostNotFound);
        }

        /// <summary>True for an address a monitor must never reach. Fails closed on null.</summary>
        public static bool IsBlockedAddress(IPAddress? address)
        {
            if (address is null)
            {
                return true;
            }

            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }
            else if (address.AddressFamily == AddressFamily.InterNetworkV6 && _nat64.Contains(address))
            {
                address = new IPAddress(address.GetAddressBytes().AsSpan(12, 4));
            }

            return Array.Exists(_blockedNetworks, network => network.Contains(address));
        }

        private static bool IsPublicDomainName(Uri uri)
        {
            var host = uri.IdnHost.TrimEnd('.');
            return uri.HostNameType == UriHostNameType.Dns
                && !IPAddress.TryParse(host, out _)
                && host.Contains('.', StringComparison.Ordinal)
                && !Array.Exists(_internalSuffixes, suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Resolves <paramref name="host"/> (a literal IP is itself). One blocked address refuses the host.</summary>
        private async Task<IPAddress[]> ResolveCheckedAsync(string host, CancellationToken cancellationToken)
        {
            IPAddress[] addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
                ? [literal]
                : await _resolve(host, cancellationToken).ConfigureAwait(false);

            if (addresses.Length == 0)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }

            if (Array.Exists(addresses, address => _isBlocked(address)))
            {
                throw new MonitorOutboundBlockedException();
            }

            return addresses;
        }
    }
}
