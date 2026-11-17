using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Blocks.Hosting.Web;

/// <summary>
/// Serves the console shell (index.html) with the response's CSP style nonce (meta[name=csp-nonce]). Ported from
/// logic's <c>Middleware/SpaShell.cs</c> (middleware, GET/HEAD only, never <c>/api</c>, never a file) with os's probe
/// guard (<see cref="SpaFallbackGuard"/>). Needs <see cref="SecurityHeadersMiddleware.UseConsoleSecurityHeaders"/>
/// earlier in the pipeline, which sets the nonce.
/// <para>
/// Middleware rather than a fallback endpoint (logic's finding): a fallback endpoint is a routing candidate for a
/// request that reached a real API route with the wrong verb, so routing answers it instead of 405, and constraining
/// its route to exclude <c>/api</c> turns those 405s into 404s. As middleware, <c>/api/**</c> is left entirely to the
/// router: a wrong method is a 405 and an unknown API route is a 404 in every area (design §7.4).
/// </para>
/// </summary>
public static class SpaShell
{
    /// <summary>
    /// The shell template from the web root, or null when there is no built client. Read after
    /// <see cref="RuntimeConfigRewriter.RewriteRuntimeConfigAsync"/> filled the runtime placeholders.
    /// </summary>
    public static async Task<string?> ReadTemplateAsync(string? webRootPath)
    {
        var indexHtml = Path.Combine(webRootPath ?? "", "index.html");
        return File.Exists(indexHtml) ? await File.ReadAllTextAsync(indexHtml).ConfigureAwait(false) : null;
    }

    /// <summary>
    /// The SPA fallback. A GET or HEAD of "/" or "/index.html" gets the rendered shell at once (the static file
    /// middleware would otherwise send it verbatim, nonce placeholder included). Any other GET or HEAD outside
    /// <c>/api</c> that is not a file or a VCS/backup probe, and that nothing downstream answered (404 before the
    /// response started), gets the shell too. Put it before static files and the Genesis middleware.
    /// </summary>
    public static IApplicationBuilder MapSpaFallback(this IApplicationBuilder app, string indexHtmlTemplate)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(indexHtmlTemplate);
        return app.Use(next => context => InvokeAsync(context, next, indexHtmlTemplate));
    }

    private static async Task InvokeAsync(HttpContext context, RequestDelegate next, string template)
    {
        if (IsRootRequest(context.Request))
        {
            await WriteAsync(context, template).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);

        if (IsFallbackCandidate(context.Request) &&
            context.Response.StatusCode == StatusCodes.Status404NotFound &&
            !context.Response.HasStarted)
        {
            // Clear the 404 but keep the style-nonce seed cookie, as os's fallback endpoint did.
            var cookies = context.Response.Headers.SetCookie;
            context.Response.Clear();
            context.Response.Headers.SetCookie = cookies;
            await WriteAsync(context, template).ConfigureAwait(false);
        }
    }

    /// <summary>The methods the shell answers: GET and HEAD.</summary>
    public static bool IsPageMethod(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method);

    /// <summary>A GET or HEAD for "/" or "/index.html".</summary>
    public static bool IsRootRequest(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsPageMethod(request.Method)) return false;
        var path = request.Path.Value;
        return path is "/" or "" or null || string.Equals(path, "/index.html", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when the last path segment has a dot. A missing asset must stay a 404: answering a
    /// missing .js chunk with HTML turns a deploy problem into a parse error in the browser.
    /// </summary>
    public static bool LooksLikeAFile(PathString path)
    {
        var value = path.Value;
        if (string.IsNullOrEmpty(value)) return false;

        var lastSegment = value.AsSpan(value.LastIndexOf('/') + 1);
        return lastSegment.Contains('.');
    }

    private static bool IsFallbackCandidate(HttpRequest request) =>
        IsPageMethod(request.Method) &&
        !request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) &&
        !LooksLikeAFile(request.Path) &&
        !SpaFallbackGuard.IsHiddenOrVcsProbe(request.Path.Value);

    private static Task WriteAsync(HttpContext context, string template)
    {
        if (context.Items[ConsoleSecurity.StyleNonceItemKey] is not string nonce)
        {
            throw new InvalidOperationException(
                "No style nonce for the console shell: call UseConsoleSecurityHeaders() before MapSpaFallback().");
        }

        context.Response.ContentType = "text/html; charset=utf-8";
        return context.Response.WriteAsync(ContentSecurityPolicy.RenderIndex(template, nonce));
    }
}
