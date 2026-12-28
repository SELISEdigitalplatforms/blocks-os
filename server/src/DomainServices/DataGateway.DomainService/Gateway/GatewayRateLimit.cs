using Blocks.Genesis;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DataGateway.DomainService.Gateway;

/// <summary>
/// The data gateway's rate limit, bound from configuration section <see cref="SectionName"/>. The limit itself is the
/// service's own <c>UserRateLimitPerSecond</c>, and gateway requests share its count with the caller's other requests.
/// </summary>
public sealed class GatewayRateLimitOptions
{
    public const string SectionName = "DataGateway:RateLimits";

    /// <summary>False switches the limit off for the data gateway only.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Counts a data gateway request against its signed-in user or client. Genesis's rate-limit middleware counts only
/// endpoints that require sign-in; the gateway's do not (a schema can be public) and the token is validated by
/// <see cref="GatewayCallerResolver"/>, so every transport calls this once per HTTP request, right after the caller is
/// known. The counting is Genesis's (<see cref="UserRateLimit"/>). Anonymous requests are not counted here:
/// limiting them belongs in front of the service (docs/devops-handoff.md, "Data gateway rate limit").
/// </summary>
public static class GatewayRateLimit
{
    /// <summary>
    /// Counts the request against its signed-in caller and returns whether it may run; an anonymous one always may.
    /// When it may not, <c>Retry-After</c> is already set and the caller of this method writes the answer.
    /// </summary>
    public static Task<bool> TryAcquireAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var options = context.RequestServices?.GetService<IOptions<GatewayRateLimitOptions>>()?.Value;
        return options is { Enabled: false } ? Task.FromResult(true) : UserRateLimit.TryAcquireAsync(context);
    }

    /// <summary>Binds the setting and logs once at startup when the limit is off.</summary>
    public static IServiceCollection AddDataGatewayRateLimit(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<GatewayRateLimitOptions>()
            .Bind(configuration.GetSection(GatewayRateLimitOptions.SectionName));
        services.AddHostedService<GatewayRateLimitStartupLog>();
        return services;
    }
}

/// <summary>Warns once, when the host starts, that <see cref="GatewayRateLimitOptions.Enabled"/> is false.</summary>
internal sealed class GatewayRateLimitStartupLog(
    IOptions<GatewayRateLimitOptions> options, ILogger<GatewayRateLimitStartupLog> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
            logger.LogWarning("Data gateway rate limiting is OFF: its requests are not limited.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
