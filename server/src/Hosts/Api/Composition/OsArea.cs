using Api.Composition.Os;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Web;
using Blocks.Lmt.Utilities;
using Cloud.DomainService.Utilities;
using Configuration.DomainService.Actions.Transfer;
using Configuration.DomainService.ApiEndpoints.Transfer;
using Configuration.DomainService.DataGateway.Transfer;
using Configuration.DomainService.Integration.Transfer;
using Configuration.DomainService.Mail.Template.Transfer;
using Configuration.DomainService.Notification.Push.Transfer;
using Configuration.DomainService.Notification.Transfer;
using Configuration.DomainService.Shared.Utilities;
using Configuration.DomainService.Captcha.Transfer;
using Configuration.DomainService.Storage.Transfer;
using Configuration.DomainService.Webhooks.Transfer;
using Identifier.DomainService.Access.Transfer;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Microsoft.AspNetCore.Mvc;

namespace Api.Composition;

/// <summary>The os area: what the old os Api host registered and ran for its own controllers (design §7.3, §7.4).</summary>
public static class OsArea
{
    /// <summary>os's multipart limit (old <c>Program.cs</c>: <c>MultipartBodyLengthLimit = 15 * 1024 * 1024</c>).</summary>
    public const long FormLimitBytes = 15 * 1024 * 1024;

    /// <summary>
    /// os's services (identifier, cloud, LMT, configuration) and its MVC filters, scoped to <c>Api.Controllers.Os</c>.
    /// os reads no key kept per area, so its services take the root configuration; <paramref name="areas"/> is
    /// there for the day one is added (only readers given <c>areas.For("os")</c> may use one, design §7.6).
    /// </summary>
    public static IServiceCollection AddOsArea(this IServiceCollection services, IConfiguration configuration, AreaConfiguration areas)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(areas);

        // Before AddApplicationServices, which only adds its no-op default when nothing is registered yet.
        services.AddSingleton<IRepositoryDomainUsage, RepositoryDomainUsageAdapter>();
        services.AddApplicationServices();
        services.AddCloudDomainServices();
        services.AddCloudLmtServices();
        services.AddConfigurationServices();
        // Mail templates and notification configurations import and export (story #258); the jobs run in the os worker part.
        services.AddMailTemplateTransfer();
        services.AddNotificationConfigTransfer();
        // Action switches and webhooks import and export (story #258); the jobs run in the os worker part.
        services.AddActionTransfer();
        services.AddWebhookTransfer();
        // Push settings, API endpoint settings and storage configurations import and export (story #258); jobs in the os worker part.
        services.AddPushSettingsTransfer();
        services.AddApiEndpointSettingsTransfer();
        services.AddStorageConfigTransfer();
        services.AddCaptchaTransfer();
        // Platform data access, IAM roles and permissions, and integrations (export only); jobs in the os worker part.
        services.AddPlatformDataAccessTransfer();
        services.AddIamTransfer();
        services.AddMfaTransfer();
        services.AddAuthenticationTransfer();
        services.AddIntegrationTransfer();
        services.AddPlatformAdmin();

        services.Configure<MvcOptions>(options => options.Conventions.Add(new OsFiltersConvention()));
        return services;
    }

    /// <summary>
    /// os's response headers (overwrite: console CSP, <c>X-Frame-Options: DENY</c>, <c>Referrer-Policy: no-referrer</c>,
    /// <c>no-store</c> on paths without extension) on <c>/api/os/**</c>, and on <c>/api</c> and <c>/api/</c>, which the
    /// old os host answered with them too. Call after the legacy os rewrite, before anything writes a response.
    /// </summary>
    public static IApplicationBuilder UseOsArea(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseAreaSecurityHeaders(Areas.Os, AreaHeaderPolicy.OsOverwrite);
        app.UseApiRootSecurityHeaders();
        return app;
    }
}
