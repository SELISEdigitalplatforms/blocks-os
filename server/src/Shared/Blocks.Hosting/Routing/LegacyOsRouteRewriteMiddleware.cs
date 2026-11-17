using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blocks.Hosting.Routing;

/// <summary>
/// Keeps old os-host URLs working (design §7.2). A path <c>/api/&lt;path&gt;</c> whose first segment after
/// <c>/api/</c> is not an area (case-insensitive) is rewritten to the area that serves it
/// (<see cref="LegacyOsRouteResolver"/>):
/// <list type="bullet">
/// <item><c>/api/os/&lt;path&gt;</c> when an os endpoint matches it for the request's method;</item>
/// <item>else <c>/api/&lt;area&gt;/&lt;path&gt;</c> for the single other area with a matching endpoint (the old
/// console calls localization's <c>/api/Key/Gets</c>, for example, through the os host);</item>
/// <item>else <c>/api/os/&lt;path&gt;</c>: no area, or more than one non-os area, so unknown paths 404 under os.</item>
/// </list>
/// Paths that already start with an area (<c>/api/data/gateway</c>, <c>/api/OS/...</c> in any casing) and paths outside
/// <c>/api/</c> are left alone and cost no matching. The query string is kept. A CORS preflight is placed by the method
/// it announces. Must be first in the pipeline, so everything after it (forwarded headers, area headers, routing,
/// authentication, Genesis's tenant validation) sees the area path. Needs
/// <see cref="LegacyOsRouteRewriteExtensions.AddLegacyOsRouteRewrite"/>.
/// </summary>
public sealed class LegacyOsRouteRewriteMiddleware(RequestDelegate next, LegacyOsRouteResolver resolver)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (resolver.TryRewrite(context, out var rewritten))
        {
            context.Request.Path = rewritten;
        }

        return next(context);
    }
}

public static class LegacyOsRouteRewriteExtensions
{
    /// <summary>Registers <see cref="LegacyOsRouteResolver"/> (one per app; it caches the endpoint table).</summary>
    public static IServiceCollection AddLegacyOsRouteRewrite(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddRouting();
        services.TryAddSingleton<LegacyOsRouteResolver>();
        return services;
    }

    /// <summary>
    /// The old hosts' ingress path rules to other services (<see cref="OldHostIngressRules"/>), for gateway paths
    /// <c>/api/&lt;area&gt;/&lt;rest&gt;</c> the area does not serve. Without them only the os host's rule applies.
    /// </summary>
    public static IServiceCollection AddOldHostIngressRules(this IServiceCollection services, IEnumerable<OldHostIngressRule> rules)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton(new OldHostIngressRules(rules)));
        return services;
    }

    /// <summary>Adds <see cref="LegacyOsRouteRewriteMiddleware"/>. Call it first.</summary>
    public static IApplicationBuilder UseLegacyOsRouteRewrite(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var resolver = app.ApplicationServices.GetService<LegacyOsRouteResolver>()
            ?? throw new InvalidOperationException(
                "UseLegacyOsRouteRewrite needs its services: call services.AddLegacyOsRouteRewrite().");
        return app.UseMiddleware<LegacyOsRouteRewriteMiddleware>(resolver);
    }
}
