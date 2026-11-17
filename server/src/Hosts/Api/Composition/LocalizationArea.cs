using System.IO.Compression;
using Api.Composition.Localization;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Web;
using Localization.DomainService.Services;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Utilities;
using Blocks.Genesis;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Api.Composition;

/// <summary>The localization area: what the old localization Api host registered and ran for its own controllers (design §7.3, §7.4).</summary>
public static class LocalizationArea
{
    /// <summary>localization's multipart limit (old <c>Program.cs</c>: <c>MultipartBodyLengthLimit = 15 * 1024 * 1024</c>).</summary>
    public const long FormLimitBytes = 15 * 1024 * 1024;

    /// <summary>Loads the localization secret from the vault; tests replace it with a fake before the host is built.</summary>
    internal static Func<VaultType, Task<ILocalizationSecret>> SecretLoader { get; set; } =
        vaultType => LocalizationSecret.ProcessBlocksSecret(vaultType);

    public static Task<ILocalizationSecret> LoadSecretAsync(VaultType vaultType) => SecretLoader(vaultType);

    private static readonly PathString _areaPath = new("/api/" + Areas.Localization);

    /// <summary>
    /// localization's services (one <c>AddLocalizationServices</c>, shared with the worker) and response compression.
    /// The Azure OpenAI cap is the distributed one (<see cref="DistributedAssistantConcurrencyGate"/>), registered before
    /// <c>AddLocalizationServices</c>, which keeps a gate that is already there. The secret is passed in, so the lazy
    /// vault load never runs in the Api.
    /// <para>
    /// The services that read <see cref="IConfiguration"/> (the assistant: <c>AiCompletionUrl</c>, <c>ChatGptTemperature</c>,
    /// <c>Salt</c>) are given localization's view (<c>areas.For("localization")</c>), so a key kept per area is read from
    /// <c>Areas:Localization</c> (design §7.6).
    /// </para>
    /// </summary>
    public static IServiceCollection AddLocalizationArea(
        this IServiceCollection services, IConfiguration configuration, AreaConfiguration areas, ILocalizationSecret localizationSecret)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(areas);
        ArgumentNullException.ThrowIfNull(localizationSecret);

        services.TryAddSingleton<IAssistantConcurrencyGate, DistributedAssistantConcurrencyGate>();
        services.AddLocalizationServices(localizationSecret);

        // Every registered service of the domain library that reads IConfiguration (the assistant, notifications, key
        // timeline, glossary) gets localization's view, so a key kept per area (NotificationServiceUrl) is found.
        var view = areas.For(Areas.Localization);
        var domainAssembly = typeof(ServiceRegistry).Assembly;
        foreach (var descriptor in services.Where(d => d.ImplementationType?.Assembly == domainAssembly
                     && d.ImplementationType.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IConfiguration)))).ToList())
        {
            var implementation = descriptor.ImplementationType!;
            services.Remove(descriptor);
            services.Add(new ServiceDescriptor(descriptor.ServiceType, sp => ActivatorUtilities.CreateInstance(sp, implementation, view), descriptor.Lifetime));
        }

        services.AddSingleton<IAssistantService>(sp => ActivatorUtilities.CreateInstance<AssistantService>(
            sp,
            view,
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(AssistantService.HttpClientName)));

        // Large list payloads (Key/Gets: rows x cultures) are mostly repeated JSON; compress API responses only
        // (the middleware runs on /api/localization only, see UseLocalizationArea).
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ["application/json"];
        });
        services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        return services;
    }

    /// <summary>
    /// localization's response headers (<see cref="AreaHeaderPolicy.SetIfAbsent"/>: keeps the UILM <c>ETag</c> and
    /// <c>no-cache</c>) and response compression, both on <c>/api/localization/**</c> only.
    /// </summary>
    public static IApplicationBuilder UseLocalizationArea(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseAreaSecurityHeaders(Areas.Localization, AreaHeaderPolicy.SetIfAbsent);
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments(_areaPath, StringComparison.OrdinalIgnoreCase),
            branch => branch.UseResponseCompression());
        return app;
    }
}
