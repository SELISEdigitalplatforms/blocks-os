using System.Net;
using Blocks.Hosting.Routing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.Hosting.Web;

/// <summary>
/// Forwarded headers, moved from os (<c>ProgramStartup.AddKnownForwardedHeaders</c>, <c>app.UseForwardedHeaders()</c>).
/// Applied to os paths and the console only, as today (design §7.4): the other areas never had it, so logic's
/// recorded proxy caller IP does not change.
/// </summary>
public static class ForwardedHeadersSetup
{
    private static readonly PathString _apiPath = new("/api");
    private static readonly PathString _osPath = new("/api/" + Areas.Os);

    /// <summary>
    /// Trusts forwarded headers only from the configured ingress proxies/networks. Without
    /// configuration nothing is registered, which keeps ASP.NET's default trusted-proxy behaviour.
    /// </summary>
    public static IServiceCollection AddBlocksForwardedHeaders(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var knownForwardedProxies = configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
        var knownForwardedNetworks = configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [];
        if (knownForwardedProxies.Length > 0 || knownForwardedNetworks.Length > 0)
        {
            services.Configure<ForwardedHeadersOptions>(options =>
                ConfigureKnownForwarders(options, knownForwardedProxies, knownForwardedNetworks));
        }

        return services;
    }

    /// <summary>
    /// <c>UseForwardedHeaders()</c> for <c>/api/os/**</c> and everything outside <c>/api</c>. Call it right after
    /// the legacy os rewrite, so old os URLs are covered too.
    /// </summary>
    public static IApplicationBuilder UseBlocksForwardedHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseWhen(
            context => context.Request.Path.StartsWithSegments(_osPath, StringComparison.OrdinalIgnoreCase)
                || !context.Request.Path.StartsWithSegments(_apiPath, StringComparison.OrdinalIgnoreCase),
            branch => branch.UseForwardedHeaders());
    }

    private static void ConfigureKnownForwarders(ForwardedHeadersOptions options, string[] knownForwardedProxies, string[] knownForwardedNetworks)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (var value in knownForwardedProxies)
        {
            if (IPAddress.TryParse(value, out var proxy)) options.KnownProxies.Add(proxy);
            else Console.Error.WriteLine($"Invalid ForwardedHeaders:KnownProxies value '{value}' was ignored.");
        }
        foreach (var value in knownForwardedNetworks)
        {
            if (System.Net.IPNetwork.TryParse(value, out var network)) options.KnownIPNetworks.Add(network);
            else Console.Error.WriteLine($"Invalid ForwardedHeaders:KnownNetworks value '{value}' was ignored.");
        }
    }
}
