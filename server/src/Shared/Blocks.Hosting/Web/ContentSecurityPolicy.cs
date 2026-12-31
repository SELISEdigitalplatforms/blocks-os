using Microsoft.Extensions.Configuration;

namespace Blocks.Hosting.Web;

/// <summary>
/// Builds the SPA's Content-Security-Policy from configuration.
/// <para>
/// The origins are derived from the same <c>FrontendRuntime</c> section that fills the
/// SPA's runtime config, so the policy describes whatever environment the host is
/// actually running in. They used to be a hardcoded list of <c>dev-*</c> hosts, which
/// meant the policy was correct on dev and would have blocked the SPA from reaching its
/// own IAM and API everywhere else.
/// </para>
/// </summary>
public static class ContentSecurityPolicy
{
    /// <summary>
    /// <c>FrontendRuntime</c> keys holding an origin the SPA makes requests to. Anything
    /// not derivable from these (a CDN, a third-party service) goes in
    /// <c>Csp:ExtraConnectSrc</c> / <c>Csp:ExtraImgSrc</c> rather than back into code.
    /// </summary>
    internal static readonly string[] ConnectOriginKeys =
    [
        "BLOCKS_API_BASE_URL",
        "BLOCKS_IAM_BASE_URL",
        "BLOCKS_IDP_BASE_URL",
        "BLOCKS_CONSTRUCT_URL",
        "BLOCKS_LOCALIZATION_BASE_URL",
        "BLOCKS_AGENTS_BASE_URL",
        "BLOCKS_DATA_BASE_URL",
        "BLOCKS_UTILITIES_BASE_URL",
        "BLOCKS_LOGIC_BASE_URL",
        "BLOCKS_MONITOR_BASE_URL",
        "BLOCKS_RELEASE_BASE_URL",
        "BLOCKS_STUDIO_BASE_URL",
        "BLOCKS_OS_BASE_URL",
        "BLOCKS_OS_URL",
        "BLOCKS_APP_URL",
        // the blocks-functions user API (deploy, status, live, runs, logs, scans) the console calls directly.
        "BLOCKS_FUNCTIONS_BASE_URL",
        // billing's public checkout API (/checkout/v1), called by the console's checkout page.
        "BLOCKS_BILLING_BASE_URL",
        // data: fetched by the data-gateway schema preview and the import modal.
        "BLOCKS_GRAPHQL_PUBLIC_URL",
        "BLOCKS_DATA_IMPORT_SAMPLE_FILE",
    ];

    /// <summary>
    /// Hosts the SPA opens a WebSocket to: the notification hub on blocks-logic. CSP does not
    /// let an <c>https:</c> source match a <c>wss:</c> URL, so without the <c>wss:</c> twin the
    /// browser refuses the socket before sending it and no live notification ever arrives.
    /// </summary>
    internal static readonly string[] WebSocketOriginKeys =
    [
        "BLOCKS_LOGIC_BASE_URL",
    ];

    /// <summary>Where a login POST may be sent: the identity host and the SPA's own host.</summary>
    internal static readonly string[] FormActionOriginKeys =
    [
        "BLOCKS_IAM_BASE_URL",
        "BLOCKS_IDP_BASE_URL",
        "BLOCKS_OS_BASE_URL",
        "BLOCKS_OS_URL",
    ];

    /// <summary>
    /// Stands in for the style nonce (see <see cref="StyleNonce"/>): in the policy built at
    /// startup and in the built index.html (meta[name=csp-nonce]). Replaced on every response.
    /// </summary>
    public const string StyleNoncePlaceholder = "__CSP_STYLE_NONCE__";

    /// <summary>The policy for one response, with the placeholder swapped for its nonce.</summary>
    public static string WithStyleNonce(string policy, string nonce)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrEmpty(nonce);
        return policy.Replace(StyleNoncePlaceholder, nonce, StringComparison.Ordinal);
    }

    /// <summary>The SPA shell for one response, carrying the same nonce as its header.</summary>
    public static string RenderIndex(string indexHtmlTemplate, string nonce)
    {
        ArgumentNullException.ThrowIfNull(indexHtmlTemplate);
        ArgumentException.ThrowIfNullOrEmpty(nonce);
        return indexHtmlTemplate.Replace(StyleNoncePlaceholder, nonce, StringComparison.Ordinal);
    }

    public static string Build(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var runtime = configuration.GetSection("FrontendRuntime");
        var csp = configuration.GetSection("Csp");

        return BuildPolicy(
            connectSrc: Origins(runtime, ConnectOriginKeys)
                .Concat(Origins(runtime, WebSocketOriginKeys).Select(ToWebSocketOrigin))
                .Concat(Split(csp["ExtraConnectSrc"])),
            imgSrc: Split(csp["ExtraImgSrc"]),
            formAction: Origins(runtime, FormActionOriginKeys).Concat(Split(csp["ExtraFormAction"])),
            frameSrc: Split(csp["ExtraFrameSrc"]),
            mediaSrc: Split(csp["ExtraMediaSrc"]));
    }

    /// <summary>
    /// The policy itself, separated from configuration so it can be asserted directly.
    /// Public rather than internal because the test project has no InternalsVisibleTo.
    /// </summary>
    public static string BuildPolicy(
        IEnumerable<string?> connectSrc,
        IEnumerable<string?> imgSrc,
        IEnumerable<string?> formAction,
        IEnumerable<string?>? frameSrc = null,
        IEnumerable<string?>? mediaSrc = null)
    {
        var frame = Normalize(frameSrc ?? []);
        var media = Normalize(mediaSrc ?? []);
        var connect = Normalize(connectSrc);
        var img = Normalize(imgSrc);
        var form = Normalize(formAction);

        return string.Join(
            " ",
            "default-src 'self';",
            "script-src 'self';",

            // Styles. <style> elements need the style nonce (StyleNonce). Radix (react-remove-scroll),
            // vaul, sonner, cmdk, input-otp and mailcraft create them at runtime; /csp-nonce.js
            // stamps the nonce on every <style> made through document.createElement, and the
            // server writes it into index.html (see WithStyleNonce / RenderIndex).
            //
            // style attributes stay allowed through style-src-attr only. Markup and library
            // code set them (email bodies, mailcraft blocks), they cannot carry a nonce, and
            // an attribute cannot load a script; script-src stays strict, which is the
            // directive that matters for injection.
            $"style-src 'self' 'nonce-{StyleNoncePlaceholder}';",
            "style-src-attr 'unsafe-inline';",

            $"img-src 'self' data: blob:{Suffix(img)};",
            "font-src 'self' data:;",
            // data console file previews: the PDF iframe and the video/audio players load the pre-signed storage URL
            // itself, so the storage host comes from Csp:ExtraFrameSrc / ExtraMediaSrc (set per environment). No blob:
            // here. No worker-src either: Vite emits Monaco's `?worker` imports as same-origin files, which the
            // fallback to script-src 'self' allows.
            $"frame-src 'self'{Suffix(frame)};",
            $"media-src 'self'{Suffix(media)};",
            $"connect-src 'self'{Suffix(connect)};",
            "frame-ancestors 'none';",
            "base-uri 'self';",
            // monitor's and data's consoles had it (Build_KeepsTheFramingAndObjectRestrictions); the one console keeps it.
            "object-src 'none';",
            $"form-action 'self'{Suffix(form)}");
    }

    /// <summary>Reduce configured values to distinct, sorted origins.</summary>
    private static List<string> Normalize(IEnumerable<string?> values) =>
        values
            .Select(ToOrigin)
            .Where(origin => origin is not null)
            .Select(origin => origin!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(origin => origin, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static IEnumerable<string?> Origins(IConfiguration section, IEnumerable<string> keys) =>
        keys.Select(key => section[key]);

    /// <summary>
    /// A CSP source is an origin, so any path, query or trailing slash is dropped. A value
    /// that is not an absolute http(s) or ws(s) URL is ignored rather than emitted verbatim, so
    /// a malformed secret cannot inject a directive.
    /// </summary>
    public static string? ToOrigin(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)) return null;

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps
            && uri.Scheme != Uri.UriSchemeWs && uri.Scheme != Uri.UriSchemeWss) return null;

        return uri.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>
    /// The wss origin a browser uses to open a socket to an https host, or null. Plain http and
    /// ws hosts get no socket allowance: an unencrypted socket would carry the session token and
    /// notification payloads in clear text.
    /// </summary>
    public static string? ToWebSocketOrigin(string? value)
    {
        var origin = ToOrigin(value);
        if (origin is null) return null;

        if (origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return "wss://" + origin["https://".Length..];
        if (origin.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            return origin;
        return null;
    }

    /// <summary>Space- or comma-separated list, for origins no runtime key describes.</summary>
    public static IEnumerable<string?> Split(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Suffix(List<string> origins) =>
        origins.Count == 0 ? string.Empty : " " + string.Join(" ", origins);
}
