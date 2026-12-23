using System.Net;
using System.Net.Sockets;
using Configuration.DomainService.Webhooks;

namespace Scheduler.DomainService.Services
{
    /// <summary>
    /// Outbound rules of schedule webhooks: http or https, public addresses only
    /// (<see cref="WebhookAddressPolicy"/>). Two layers:
    /// <list type="number">
    /// <item><see cref="IsUrlAllowedAsync"/> when a schedule is saved: gives the user an early answer.</item>
    /// <item><see cref="CreateHandler"/> at every send: resolves again and connects to the checked addresses only. It
    /// covers DNS that changed after the save, every redirect hop, and schedules saved before the rule.</item>
    /// </list>
    /// </summary>
    public sealed class ScheduleWebhookGuard
    {
        public const string NotAllowedMessage = "The webhook URL must be an http or https URL with a public address.";

        /// <summary>How long a save waits for DNS.</summary>
        internal static readonly TimeSpan SaveDnsTimeout = TimeSpan.FromSeconds(5);

        private readonly IWebhookDnsResolver _resolver;
        private readonly Func<IPAddress, bool> _isPublic;

        public ScheduleWebhookGuard()
            : this(new SystemDnsResolver(), WebhookAddressPolicy.IsPublic)
        {
        }

        /// <summary>Test seam: a host resolver and the address rule.</summary>
        internal ScheduleWebhookGuard(IWebhookDnsResolver resolver, Func<IPAddress, bool>? isPublic = null)
        {
            _resolver = resolver;
            _isPublic = isPublic ?? WebhookAddressPolicy.IsPublic;
        }

        /// <summary>
        /// False when the URL is not http(s) or its host has an address that is not public. A host that cannot be
        /// resolved now is let through: a DNS outage must not block a save, and every send checks again.
        /// </summary>
        public async Task<bool> IsUrlAllowedAsync(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return false;
            }

            using var timeout = new CancellationTokenSource(SaveDnsTimeout);
            try
            {
                await ResolveCheckedAsync(uri.IdnHost, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is WebhookAddressRejectedException or ArgumentException)
            {
                return false;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                return true;
            }
        }

        /// <summary>
        /// The webhook client's handler. No ambient proxy: the callback would then check the proxy's address, not the
        /// receiver's.
        /// </summary>
        public SocketsHttpHandler CreateHandler() => new()
        {
            UseProxy = false,
            ConnectCallback = ConnectAsync,
        };

        private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        {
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

        /// <summary>The host's addresses (a literal IP is its own), when every one is public.</summary>
        private async Task<IPAddress[]> ResolveCheckedAsync(string host, CancellationToken cancellationToken)
        {
            var addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
                ? [literal]
                : await _resolver.ResolveAsync(host, cancellationToken).ConfigureAwait(false);
            return addresses.All(_isPublic) ? addresses : throw new WebhookAddressRejectedException();
        }
    }
}
