using Blocks.Hosting.Routing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.Hosting.Web;

/// <summary>
/// The security-header behaviour each old Api host had on its <c>/api</c> paths (design §7.4). Each area keeps
/// its own on <c>/api/&lt;area&gt;</c>.
/// </summary>
public enum AreaHeaderPolicy
{
    /// <summary>
    /// os (<c>ProgramStartup.ApplySecurityHeaders</c>): overwrites nosniff, <c>X-Frame-Options: DENY</c>,
    /// <c>Referrer-Policy: no-referrer</c>, Permissions-Policy, HSTS and the console CSP; <c>no-store</c> on paths
    /// without an extension.
    /// </summary>
    OsOverwrite,

    /// <summary>
    /// data, localization, monitor (<c>SecurityHeadersMiddleware</c>): sets nosniff, <c>X-Frame-Options: DENY</c>,
    /// <c>Referrer-Policy: strict-origin-when-cross-origin</c>, Permissions-Policy and HSTS; CSP and
    /// <c>Cache-Control</c> only if the response has none (keeps UILM <c>ETag</c>/<c>no-cache</c>).
    /// </summary>
    SetIfAbsent,

    /// <summary>
    /// logic (<c>SecurityHeaders.Apply</c> on <c>/api</c>): nosniff and HSTS only, each only if absent (keeps
    /// function/proxy <c>CSP: sandbox</c>, <c>Cache-Control</c>, <c>ETag</c>).
    /// </summary>
    LogicApiMinimal,
}

/// <summary>
/// The console's CSP (built once from <c>FrontendRuntime</c> + <c>Csp</c>, os's <see cref="ContentSecurityPolicy"/>)
/// and the process-local style nonce key, shared by the console and every area.
/// </summary>
public sealed class ConsoleSecurity
{
    /// <summary>Key of the response's style nonce in <see cref="HttpContext.Items"/> (as os/data/localization/monitor).</summary>
    public const string StyleNonceItemKey = "csp-style-nonce";

    public ConsoleSecurity(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ContentSecurityPolicy = Web.ContentSecurityPolicy.Build(configuration);
        StyleNonces = StyleNonce.CreateWithRandomKey();
    }

    /// <summary>The policy with <see cref="Web.ContentSecurityPolicy.StyleNoncePlaceholder"/> in it.</summary>
    public string ContentSecurityPolicy { get; }

    public StyleNonce StyleNonces { get; }

    /// <summary>The response's style nonce (stable per browser), kept in <see cref="StyleNonceItemKey"/>.</summary>
    internal string NonceFor(HttpContext context)
    {
        if (context.Items[StyleNonceItemKey] is string existing)
        {
            return existing;
        }

        var nonce = StyleNonces.ForRequest(context);
        context.Items[StyleNonceItemKey] = nonce;
        return nonce;
    }

    internal static ConsoleSecurity From(IApplicationBuilder app)
    {
        const string propertyKey = "Blocks.Hosting.ConsoleSecurity";
        if (app.Properties.TryGetValue(propertyKey, out var existing) && existing is ConsoleSecurity cached)
        {
            return cached;
        }

        var security = app.ApplicationServices.GetService<ConsoleSecurity>()
            ?? new ConsoleSecurity(app.ApplicationServices.GetRequiredService<IConfiguration>());
        app.Properties[propertyKey] = security;
        return security;
    }
}

/// <summary>Header middlewares ported from each old host, unchanged, and scoped by path.</summary>
public static class SecurityHeadersMiddleware
{
    private static readonly PathString _apiPath = new("/api");

    /// <summary>
    /// Applies <paramref name="policy"/> to <c>/api/&lt;area&gt;/**</c> only. Put it after the legacy os rewrite and
    /// before anything that writes a response.
    /// </summary>
    public static IApplicationBuilder UseAreaSecurityHeaders(this IApplicationBuilder app, string area, AreaHeaderPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!Enum.IsDefined(policy)) throw new ArgumentOutOfRangeException(nameof(policy), policy, null);
        var areaPath = _apiPath.Add("/" + Areas.Normalize(area));
        var security = ConsoleSecurity.From(app);

        RequestDelegate Middleware(RequestDelegate next) => policy switch
        {
            AreaHeaderPolicy.OsOverwrite => context => OsOverwriteAsync(context, next, security),
            AreaHeaderPolicy.SetIfAbsent => context => SetIfAbsentAsync(context, next, security),
            _ => context => LogicApiMinimalAsync(context, next),
        };

        return app.UseWhen(
            context => context.Request.Path.StartsWithSegments(areaPath, StringComparison.OrdinalIgnoreCase),
            branch => branch.Use(Middleware));
    }

    /// <summary>
    /// os's console headers (overwrite, console CSP with the style nonce, seed cookie, <c>no-store</c> for HTML and
    /// SPA routes) on everything outside <c>/api</c>.
    /// </summary>
    public static IApplicationBuilder UseConsoleSecurityHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var security = ConsoleSecurity.From(app);
        return app.UseWhen(
            context => !context.Request.Path.StartsWithSegments(_apiPath, StringComparison.OrdinalIgnoreCase),
            branch => branch.Use(next => context => OsOverwriteAsync(context, next, security)));
    }

    /// <summary>
    /// os's headers (<see cref="AreaHeaderPolicy.OsOverwrite"/>) on exactly <c>/api</c> and <c>/api/</c>, which belong
    /// to no area (the legacy os rewrite leaves them alone) but got os's headers on the old os host.
    /// </summary>
    public static IApplicationBuilder UseApiRootSecurityHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var security = ConsoleSecurity.From(app);
        return app.UseWhen(
            context => context.Request.Path.Value is { } path
                && (path.Equals("/api", StringComparison.OrdinalIgnoreCase) || path.Equals("/api/", StringComparison.OrdinalIgnoreCase)),
            branch => branch.Use(next => context => OsOverwriteAsync(context, next, security)));
    }

    // ---- os: import/blocks-os/server/Api/ProgramStartup.cs (UseSecurityHeaders / ApplySecurityHeaders) ----

    private static Task OsOverwriteAsync(HttpContext context, RequestDelegate next, ConsoleSecurity security)
    {
        // The response's style nonce, stable per browser (see StyleNonce); the SPA shell is
        // rendered with the same value as the header.
        var styleNonce = security.NonceFor(context);

        context.Response.OnStarting(() =>
        {
            ApplyOsHeaders(context, security.ContentSecurityPolicy, styleNonce);
            return Task.CompletedTask;
        });

        return next(context);
    }

    internal static void ApplyOsHeaders(HttpContext context, string contentSecurityPolicy, string styleNonce)
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
        // Runtime config is an external /runtime-config.js (no inline script), so script-src
        // stays strict. The hosts come from configuration -- see ContentSecurityPolicy.
        headers["Content-Security-Policy"] = ContentSecurityPolicy.WithStyleNonce(contentSecurityPolicy, styleNonce);

        var path = context.Request.Path.Value ?? "";
        if (path == "/" || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("runtime-config.js", StringComparison.OrdinalIgnoreCase) ||
            !Path.HasExtension(path))
        {
            // HTML / SPA routes / runtime config: do not cache so previews pick up header/config changes.
            headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
            headers["Pragma"] = "no-cache";
        }
        else if (path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase))
        {
            // Content-hashed Vite assets are immutable.
            headers["Cache-Control"] = "public, max-age=31536000, immutable";
        }
    }

    // ---- data/localization/monitor: import/blocks-data/server/Api/Middleware/SecurityHeadersMiddleware.cs ----

    private static async Task SetIfAbsentAsync(HttpContext context, RequestDelegate next, ConsoleSecurity security)
    {
        var styleNonce = security.NonceFor(context);
        var policy = ContentSecurityPolicy.WithStyleNonce(security.ContentSecurityPolicy, styleNonce);

        // Sets the headers now and again when the response starts.
        ApplySetIfAbsent(context, policy);
        context.Response.OnStarting(() =>
        {
            ApplySetIfAbsent(context, policy);
            return Task.CompletedTask;
        });

        await next(context).ConfigureAwait(false);
    }

    internal static void ApplySetIfAbsent(HttpContext context, string contentSecurityPolicy)
    {
        var headers = context.Response.Headers;
        var path = context.Request.Path.Value ?? string.Empty;

        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";

        if (!headers.ContainsKey("Content-Security-Policy"))
        {
            headers["Content-Security-Policy"] = contentSecurityPolicy;
        }

        if (!headers.ContainsKey("Cache-Control"))
        {
            ApplyCacheControl(headers, path);
        }
    }

    private static void ApplyCacheControl(IHeaderDictionary headers, string path)
    {
        if (path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
            || path == "/"
            || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("runtime-config.js", StringComparison.OrdinalIgnoreCase)
            || !Path.HasExtension(path))
        {
            headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
            headers["Pragma"] = "no-cache";
        }
        else if (path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase))
        {
            headers["Cache-Control"] = "public, max-age=31536000, immutable";
        }
    }

    // ---- logic: import/blocks-logic/server/Api/Security/SecurityHeaders.cs (Apply, the /api branch) ----

    private static Task LogicApiMinimalAsync(HttpContext context, RequestDelegate next)
    {
        // OnStarting, so headers a controller already set (proxy/function sandbox CSP) are seen and kept.
        context.Response.OnStarting(() =>
        {
            ApplyLogicApi(context.Response.Headers);
            return Task.CompletedTask;
        });

        return next(context);
    }

    internal static void ApplyLogicApi(IHeaderDictionary headers)
    {
        SetIfAbsent(headers, "X-Content-Type-Options", "nosniff");
        SetIfAbsent(headers, "Strict-Transport-Security", "max-age=31536000; includeSubDomains");
    }

    private static void SetIfAbsent(IHeaderDictionary headers, string name, string value)
    {
        if (!headers.ContainsKey(name)) headers[name] = value;
    }
}
