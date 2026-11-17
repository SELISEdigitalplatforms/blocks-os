using Api.Composition.Monitor;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monitor.DomainService;
using Monitor.DomainService.Health;
using Monitor.DomainService.Health.Services;

namespace Api.Composition;

/// <summary>The monitor area: what the old monitor Api host registered and ran for its own controllers (design §7.3, §7.4, §9.2).</summary>
public static class MonitorArea
{
    /// <summary>monitor's multipart limit (old <c>Program.cs</c>: <c>MultipartBodyLengthLimit = 15 * 1024 * 1024</c>).</summary>
    public const long FormLimitBytes = 15 * 1024 * 1024;

    /// <summary>
    /// The old host's infrastructure diagnostics (<c>app.Map("/health/databases")</c>), now under the area
    /// (design §7.1). Safe group labels only.
    /// </summary>
    public const string DatabaseDiagnosticsPath = "/api/monitor/health/databases";

    /// <summary>
    /// monitor's services and its MVC filter, scoped to <c>Api.Controllers.Monitor</c>. Heartbeats go to Redis
    /// (<see cref="RedisHeartbeatStore"/>), so any replica can take a ping and Monitor.Worker's checker sees it. No
    /// hosted service: the health-check loop runs only in Monitor.Worker, under its leader lease. monitor reads no key
    /// kept per area (<c>AlertServiceUrl</c>, <c>NotificationServiceUrl</c> and <c>RootTenantId</c> are root keys), so
    /// its services take the root configuration; <paramref name="areas"/> is there for the day one is added.
    /// </summary>
    public static IServiceCollection AddMonitorArea(this IServiceCollection services, IConfiguration configuration, AreaConfiguration areas)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(areas);

        // Before AddMonitorServices, whose in-memory default is only a fallback.
        services.TryAddSingleton<IHeartbeatStore, RedisHeartbeatStore>();
        services.AddMonitorServices();
        // The checker runs in Monitor.Worker: a heartbeat config change made here signals its leader instead of
        // reloading a checker that does not run in the Api.
        services.Replace(ServiceDescriptor.Singleton<HealthCheckService, SignallingHealthCheckService>());

        services.Configure<MvcOptions>(options => options.Conventions.Add(new MonitorFiltersConvention()));
        return services;
    }

    /// <summary>
    /// monitor's response headers (<see cref="AreaHeaderPolicy.SetIfAbsent"/>, the old <c>SecurityHeadersMiddleware</c>)
    /// on <c>/api/monitor/**</c>, and <c>GET /api/monitor/health/databases</c>. The diagnostics endpoint is
    /// short-circuited: like the old branch mapped before Genesis's middleware, it needs no tenant and no token.
    /// Call after the legacy os rewrite, before anything writes a response.
    /// </summary>
    public static WebApplication UseMonitorArea(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseAreaSecurityHeaders(Areas.Monitor, AreaHeaderPolicy.SetIfAbsent);

        app.MapGet(DatabaseDiagnosticsPath, async (HttpContext context, IDatabasePlacementDiagnostics diagnostics) =>
        {
            var result = await diagnostics.CheckAsync(context.RequestAborted).ConfigureAwait(false);
            context.Response.StatusCode = result.IsHealthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(result, context.RequestAborted).ConfigureAwait(false);
        }).ShortCircuit().ExcludeFromDescription();

        return app;
    }
}
