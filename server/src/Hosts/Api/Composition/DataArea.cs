using DataGateway.DomainService.Migration;
using Api.Composition.Data;
using Api.Controllers.Data;
using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Web;
using DataGateway.DomainService;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.GraphQL;
using DataGateway.DomainService.Middlewares;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Services.RegexAssistant;
using DataGateway.Rest;
using Microsoft.AspNetCore.Routing;
using Storage.DomainService.Utilities;

namespace Api.Composition;

/// <summary>The data area: what the old data Api host registered and ran for its own controllers (design §7.3, §7.4).</summary>
public static class DataArea
{
    /// <summary>data's multipart limit (old <c>Program.cs</c>: 15 MB). REST bodies (10 MB) and the 101 MB upload keep their own attributes.</summary>
    public const long FormLimitBytes = 15 * 1024 * 1024;

    /// <summary>
    /// The data services (gateway, GraphQL, REST, storage) and the schema-name route constraint. The
    /// <see cref="ICloudBuildSecret"/> is read from the vault once (the old host read it twice and set the ChatGPT
    /// values on the copy it never registered); <c>ChatGptEncryptedSecret</c> / <c>ChatGptEncryptionKey</c> from
    /// the data area's configuration win when present.
    /// </summary>
    public static async Task<IServiceCollection> AddDataAreaAsync(
        this IServiceCollection services, AreaConfiguration areas, VaultType vaultType)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(areas);

        var dataConfiguration = areas.For(Areas.Data);
        // Genesis has set up its Serilog logger (ConfigureLogAndSecretsAsync); missing vault values are reported there by name.
        using var startupLogs = new Serilog.Extensions.Logging.SerilogLoggerFactory();
        var cloudBuildSecret = await DataGateway.DomainService.Entities.CloudBuildSecret.ProcessBlocksSecret(
            vaultType, startupLogs.CreateLogger(typeof(DataGateway.DomainService.Entities.CloudBuildSecret).FullName!)).ConfigureAwait(false);
        ApplyChatGptValues(cloudBuildSecret, dataConfiguration);
        services.AddSingleton(cloudBuildSecret);

        services.Configure<RouteOptions>(options =>
            options.ConstraintMap[SchemaNameRouteConstraint.Name] = typeof(SchemaNameRouteConstraint));

        services.AddDataGatewayDomainServices();
        services.AddSchemaMigrationStep();
        UseDataViewForRegexAssistant(services, dataConfiguration);
        services.AddDataGatewayGraphQL();
        services.AddDataGatewayRest(dataConfiguration);
        services.AddDataGatewayRateLimit(dataConfiguration);
        services.AddStorageDomainServices();
        return services;
    }

    /// <summary>
    /// The regex assistant reads <c>AiCompletionUrl</c> and <c>ChatGptTemperature</c>, which may be kept per area
    /// (the per-area readers list in <c>db-scripts/seed-root.js</c>): its typed client is registered again so it is built with data's
    /// view (<c>Areas:Data:*</c> over the top-level keys), as localization's assistant gets localization's (design §7.6).
    /// </summary>
    internal static void UseDataViewForRegexAssistant(IServiceCollection services, IConfiguration dataConfiguration)
    {
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IRegexAssistantService)).ToList())
        {
            services.Remove(descriptor);
        }

        services.AddHttpClient<IRegexAssistantService, RegexAssistantService>((httpClient, provider) =>
            ActivatorUtilities.CreateInstance<RegexAssistantService>(provider, httpClient, dataConfiguration));
    }

    internal static void ApplyChatGptValues(ICloudBuildSecret secret, IConfiguration configuration)
    {
        if (configuration["ChatGptEncryptedSecret"] is { Length: > 0 } encrypted) secret.ChatGptEncryptedSecret = encrypted;
        if (configuration["ChatGptEncryptionKey"] is { Length: > 0 } key) secret.ChatGptEncryptionKey = key;
    }

    /// <summary>
    /// data's response headers (set-if-absent, so a controller's own <c>Cache-Control</c> and CSP survive) on
    /// <c>/api/data/**</c>, then the request context and the REST problem bodies, for data's paths only.
    /// </summary>
    public static IApplicationBuilder UseDataArea(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseAreaSecurityHeaders(Areas.Data, AreaHeaderPolicy.SetIfAbsent);
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments("/api/" + Areas.Data, StringComparison.OrdinalIgnoreCase),
            branch =>
            {
                branch.UseMiddleware<RequestContextMiddleware>();
                // The router answers under the REST routes with an empty 404, 405 or 415; this gives it the problem body.
                branch.UseMiddleware<RestUnsupportedMediaTypeMiddleware>();
            });
        return app;
    }

    /// <summary>GraphQL at <see cref="GatewayPaths.Prefix"/>. After <c>ConfigureMiddleware</c>, so the token is known.</summary>
    public static IEndpointConventionBuilder MapDataGraphQL(this WebApplication app) =>
        app.MapDataGatewayGraphQL(GatewayPaths.Prefix).WithDisplayName("GraphQL");
}
