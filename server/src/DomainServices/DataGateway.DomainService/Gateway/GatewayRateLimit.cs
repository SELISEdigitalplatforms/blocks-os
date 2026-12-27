using Blocks.Genesis;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DataGateway.DomainService.Gateway;

/// <summary>
/// The data gateway's rate limit, bound from configuration section <see cref="SectionName"/>. Signed-in callers have no
/// setting here: they use the service's own <c>UserRateLimitPerSecond</c> and share its count.
/// </summary>
public sealed class GatewayRateLimitOptions
{
    public const string SectionName = "DataGateway:RateLimits";

    /// <summary>False switches the limit off for the data gateway only, for signed-in and anonymous callers.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Requests per minute all anonymous callers of one project may make together; 0 is no anonymous limit.</summary>
    public int AnonymousPerMinute { get; set; } = 6000;
}

/// <summary>
/// Counts a data gateway request against its caller. Genesis's rate-limit middleware counts only endpoints that require
/// sign-in; the gateway's do not (a schema can be public) and the token is validated by <see cref="GatewayCallerResolver"/>,
/// so every transport calls this once per HTTP request, right after the caller and the tenant are known. The counting is
/// Genesis's (<see cref="UserRateLimit"/>).
/// </summary>
public static class GatewayRateLimit
{
    /// <summary>What the anonymous count is kept for, beside the project.</summary>
    internal const string AnonymousScope = "gateway";

    private const int AnonymousWindowSeconds = 60;

    /// <summary>
    /// Counts the request, against the signed-in user or client, or else against the project's shared anonymous count.
    /// Returns whether it may run; when it may not, <c>Retry-After</c> is already set and the caller writes the answer.
    /// </summary>
    public static Task<bool> TryAcquireAsync(HttpContext context, string tenantId)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        var options = context.RequestServices?.GetService<IOptions<GatewayRateLimitOptions>>()?.Value ?? new GatewayRateLimitOptions();
        return options.Enabled
            ? UserRateLimit.TryAcquireAsync(
                context, new AnonymousRateLimit(tenantId, AnonymousScope, options.AnonymousPerMinute, AnonymousWindowSeconds))
            : Task.FromResult(true);
    }

    /// <summary>Binds the settings (checked when the host starts) and logs once at startup when the limit is off.</summary>
    public static IServiceCollection AddDataGatewayRateLimit(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<GatewayRateLimitOptions>()
            .Bind(configuration.GetSection(GatewayRateLimitOptions.SectionName))
            .Validate(limits => limits.AnonymousPerMinute >= 0,
                $"{GatewayRateLimitOptions.SectionName}:{nameof(GatewayRateLimitOptions.AnonymousPerMinute)} must not be negative.")
            .ValidateOnStart();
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
