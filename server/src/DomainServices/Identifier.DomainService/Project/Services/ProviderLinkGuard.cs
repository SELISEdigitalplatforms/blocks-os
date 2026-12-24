using System.Net;
using System.Net.Sockets;
using Configuration.DomainService.Webhooks;

namespace Identifier.DomainService.Projects
{
    /// <summary>
    /// Rules for the links an external identity provider is configured with (certificate and JWKS): http or https,
    /// public addresses only (<see cref="WebhookAddressPolicy"/>). Two layers:
    /// <list type="number">
    /// <item><see cref="IsUrlAllowedAsync"/> when the provider is saved.</item>
    /// <item><see cref="CreateHandler"/> when the certificate is read: resolves again and connects to the checked
    /// addresses only, on every redirect hop too.</item>
    /// </list>
    /// </summary>
    public sealed class ProviderLinkGuard
    {
        /// <summary>Name of the <see cref="HttpClient"/> that reads a provider's certificate.</summary>
        public const string HttpClientName = "IdentityProviderCertificate";

        public const string NotAllowedCode = "key_source_url_not_allowed";
        public const string NotAllowedMessage =
            "The certificate or JWKS URL must be an http or https URL with a public address.";

        /// <summary>The size limit of a certificate upload; a larger answer is not a certificate.</summary>
        public const long MaxCertificateBytes = 2 * 1024 * 1024;

        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

        private readonly IWebhookDnsResolver _resolver;
        private readonly Func<IPAddress, bool> _isPublic;

        public ProviderLinkGuard()
            : this(new SystemDnsResolver())
        {
        }

        /// <summary>Lets a test answer without DNS and choose the address rule.</summary>
        public ProviderLinkGuard(IWebhookDnsResolver resolver, Func<IPAddress, bool>? isPublic = null)
        {
            _resolver = resolver;
            _isPublic = isPublic ?? WebhookAddressPolicy.IsPublic;
        }

        /// <summary>
        /// False when the URL is not http(s), its host does not exist, or one of its addresses is not public. A DNS
        /// server that does not answer lets the URL through: an outage must not block a save, and the read checks again.
        /// </summary>
        public async Task<bool> IsUrlAllowedAsync(string? url)
        {
            if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return false;
            }

            using var timeout = new CancellationTokenSource(Timeout);
            try
            {
                await ResolveCheckedAsync(uri.IdnHost, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is WebhookAddressRejectedException or ArgumentException
                or SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData })
            {
                return false;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                return true;
            }
        }

        /// <summary>No ambient proxy: the callback would then check the proxy's address, not the link's.</summary>
        public SocketsHttpHandler CreateHandler() => new()
        {
            UseProxy = false,
            ConnectCallback = ConnectAsync,
        };

        private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        {
            var endpoint = context.DnsEndPoint;
            var addresses = await ResolveCheckedAsync(endpoint.Host, cancellationToken).ConfigureAwait(false);

            // The checked addresses, not the name: the socket would resolve a name again.
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, endpoint.Port, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        /// <summary>The host's addresses (a literal IP is its own), when there are some and every one is public.</summary>
        private async Task<IPAddress[]> ResolveCheckedAsync(string host, CancellationToken cancellationToken)
        {
            var addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
                ? [literal]
                : await _resolver.ResolveAsync(host, cancellationToken).ConfigureAwait(false);
            return addresses.Length > 0 && addresses.All(_isPublic)
                ? addresses
                : throw new WebhookAddressRejectedException();
        }
    }
}
