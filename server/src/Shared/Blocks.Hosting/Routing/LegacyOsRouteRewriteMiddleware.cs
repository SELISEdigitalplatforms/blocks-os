using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Blocks.Hosting.Routing;

/// <summary>
/// Keeps old os URLs working (design §7.2): <c>/api/&lt;x&gt;/...</c> whose first segment after <c>/api/</c> is
/// not an area (case-insensitive) is rewritten to <c>/api/os/&lt;x&gt;/...</c>. The query string is kept. Must be
/// first in the pipeline, so everything after it (forwarded headers, area headers, routing) sees the area path.
/// </summary>
public sealed class LegacyOsRouteRewriteMiddleware(RequestDelegate next)
{
    private static readonly PathString _api = new("/api");

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (TryRewrite(context.Request.Path, out var rewritten))
        {
            context.Request.Path = rewritten;
        }

        return next(context);
    }

    /// <summary>The os path for a legacy <c>/api/&lt;x&gt;</c> path; false when the path needs no rewrite.</summary>
    public static bool TryRewrite(PathString path, out PathString rewritten)
    {
        rewritten = path;
        if (!path.StartsWithSegments(_api, StringComparison.OrdinalIgnoreCase, out var rest) || !rest.HasValue)
        {
            return false;
        }

        // rest is "/<first>[/...]"
        var value = rest.Value!;
        var end = value.IndexOf('/', 1);
        var first = end < 0 ? value[1..] : value[1..end];
        if (first.Length == 0 || Areas.All.Contains(first))
        {
            return false;
        }

        rewritten = _api.Add("/" + Areas.Os).Add(rest);
        return true;
    }
}

public static class LegacyOsRouteRewriteExtensions
{
    /// <summary>Adds <see cref="LegacyOsRouteRewriteMiddleware"/>. Call it first.</summary>
    public static IApplicationBuilder UseLegacyOsRouteRewrite(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<LegacyOsRouteRewriteMiddleware>();
    }
}
