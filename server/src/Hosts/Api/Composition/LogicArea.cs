using Functions.DomainService.TenantApp.Transfer;
using Proxy.DomainService.Transfer;
using Api.Composition.Logic;
using Blocks.Extensions.DependencyInjection;
using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Web;
using Blocks.EurolmDriver;
using DomainService.Utilities;
using Functions.DomainService.Services;
using Functions.DomainService.Utils;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Mail.DomainService.Ses;
using Mail.DomainService.Shared.Utilities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ObservabilityDriver;
using Proxy.DomainService;
using Scheduler.DomainService.Transfer;
using Scheduler.DomainService.Utils;
using Workflow.DomainService;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Transfer;

namespace Api.Composition;

/// <summary>The logic area: what the old logic Api host (and, for SES, its MailBoxSyncService) registered and ran (design §7.3, §7.4).</summary>
public static class LogicArea
{
    /// <summary>logic's multipart limit (old <c>Program.cs</c>: <c>WebhookIntakeLimits.FileRequestMaxBytes</c>, 50 MiB).</summary>
    public const long FormLimitBytes = Workflow.DomainService.Services.WebhookIntakeLimits.FileRequestMaxBytes;

    /// <summary>logic's form value limit (old <c>Program.cs</c>: <c>WebhookIntakeLimits.NonFileMaxBytes</c>, 5 MiB).</summary>
    public const int FormValueLimitBytes = (int)Workflow.DomainService.Services.WebhookIntakeLimits.NonFileMaxBytes;

    /// <summary>The Genesis notification hub (old <c>/api/notificationHub</c>, design §7.1).</summary>
    public const string NotificationHubPath = "/api/logic/notificationHub";

    /// <summary>
    /// Where workflow execution history is read from (design §7.3): the Api's own service name, the composed worker's
    /// (its logic part logs under <c>blocks-os-net-react-worker</c>, two-workers design §5), then the two old logic
    /// service names, so history written before the merge stays readable.
    /// </summary>
    public static IReadOnlyList<string> ExecutionLogCollections { get; } =
        ["blocks-os-net-react", "blocks-os-net-react-worker", "blocks-logic", "blocks-logic-worker"];

    /// <summary>The logic domain libraries: their services read configuration through logic's view (design §7.6).</summary>
    private static readonly HashSet<System.Reflection.Assembly> _logicAssemblies =
    [
        typeof(WorkflowExecutionServiceCollectionExtensions).Assembly,
        typeof(ISecretResolver).Assembly,
        typeof(ProxyServiceCollectionExtensions).Assembly,
        typeof(Scheduler.DomainService.Utils.ApplicationServiceCollectionExtensions).Assembly,
        typeof(Mail.DomainService.Shared.Utilities.ApplicationServiceCollectionExtensions).Assembly,
        typeof(DomainService.Utilities.ApplicationServiceCollectionExtensions).Assembly,
    ];

    /// <summary>
    /// logic's services (workflow engine, functions, proxy, scheduler, mail, notifier, the in-process monitor and Eurolm
    /// drivers, the storage driver, the secret catalog and logic's certificate upload), the SES receiver of the old
    /// MailBoxSyncService (<see cref="ISnsEventProcessor"/> and its validator), and logic's MVC filters, scoped to
    /// <c>Api.Controllers.Logic</c>. Shared registrations (data access, notifications, secrets, release driver) are made
    /// once in <see cref="SharedRegistrations"/>; registrations another area already made are kept as they are.
    /// <para>
    /// Every logic service that reads <see cref="IConfiguration"/> gets logic's view (<c>areas.For("logic")</c>), so a
    /// key kept under <c>Areas:Logic</c> is found (design §7.6); the options bound from configuration
    /// (<c>Workflow:ExecutionLogs</c>) are bound from the view too.
    /// </para>
    /// </summary>
    public static IServiceCollection AddLogicArea(this IServiceCollection services, IConfiguration configuration, AreaConfiguration areas)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(areas);

        var view = areas.For(Areas.Logic);

        // The in-process drivers: Monitor's facade over the services the monitor area registered (not AddMonitorServices
        // again, which would replace the monitor area's Redis heartbeat store and signalling checker), and Eurolm with
        // localization's language services left as localization registered them.
        services.TryAddScoped<IObservabilityDriverService, ObservabilityDriverService>();
        services.TryAddSingleton<IEurolmDriverService, EurolmDriverService>();
        services.TryAddSingleton<ILanguageManagementService, LanguageManagementService>();
        services.TryAddSingleton<ILanguageRepository, LanguageRepository>();

        services.RegisterAllMailApplicationServices();
        services.AddWorkflowExecutionEngine();
        services.AddProxyServices();
        services.AddProxyMigrationStep();
        services.AddSchedulerServices();
        services.AddFunctionsServices(view);
        services.AddFunctionMigration();
        // The workflow "function" step: an HTTP call to the Function App Gateway (Functions depends on Workflow).
        services.AddSingleton<Workflow.DomainService.Nodes.INodeExecutor, Functions.DomainService.Nodes.ActionFunctionNode>();
        // The storage driver's facade over the storage services the data area registered (AddStorageDomainServices).
        services.TryAddSingleton<StorageDriver.IStorageDriverService, StorageDriver.StorageDriverService>();
        services.AddNotifierSendPolicy();
        // Content access, certificate storage, the secret catalog and logic's Project/People/Service readers.
        services.AddLogicSharedServices();
        services.TryAddScoped<ILogicSecretCatalog, LogicSecretCatalog>();
        services.TryAddSingleton<ILogicCertificateUpload, LogicCertificateUpload>();
        services.AddSesReceiver();
        // Workflow export and import (story #258): the request services and the target lookups the preview uses.
        services.AddWorkflowTransfer();
        services.TryAddScoped<IWorkflowImportTargetReader, WorkflowImportTargetReader>();
        // Schedule export and import (story #258): the area and its preview; the request service is the scheduler's.
        services.AddScheduleTransfer();

        UseLogicView(services, view);
        services.Configure<ExecutionLogOptions>(view.GetSection(ExecutionLogOptions.SectionName));
        services.PostConfigure<ExecutionLogOptions>(options => options.Collections = [.. ExecutionLogCollections]);

        services.Configure<MvcOptions>(options => options.Conventions.Add(new LogicFiltersConvention()));
        return services;
    }

    /// <summary>
    /// Re-registers each logic service that takes <see cref="IConfiguration"/> so it is built with logic's view, as
    /// <see cref="LocalizationArea"/> does for localization. The function secret resolver, registered through a factory
    /// that reads <c>Functions:SecretResolver</c>, is chosen from the view the same way.
    /// </summary>
    private static void UseLogicView(IServiceCollection services, IConfiguration view)
    {
        foreach (var descriptor in services.Where(d => !d.IsKeyedService && d.ImplementationType is { } type && _logicAssemblies.Contains(type.Assembly)
                     && type.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IConfiguration)))).ToList())
        {
            var implementation = descriptor.ImplementationType!;
            var index = services.IndexOf(descriptor);
            services[index] = new ServiceDescriptor(
                descriptor.ServiceType, sp => ActivatorUtilities.CreateInstance(sp, implementation, view), descriptor.Lifetime);
        }

        services.Replace(ServiceDescriptor.Singleton<ISecretResolver>(sp => FunctionSecretResolverChoice.Create(sp, view)));
    }

    /// <summary>
    /// logic's response headers on <c>/api/logic/**</c> (<see cref="AreaHeaderPolicy.LogicApiMinimal"/>: nosniff and
    /// HSTS, each only if absent, so a function's or proxy's own <c>Content-Security-Policy: sandbox</c>,
    /// <c>Cache-Control</c> and <c>ETag</c> reach the caller unchanged), the webhook body-size raise, and
    /// <c>POST /csp-report</c> (anonymous, before authentication, as on the old logic host). Call after the legacy os
    /// rewrite, before anything writes a response.
    /// </summary>
    public static WebApplication UseLogicArea(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseAreaSecurityHeaders(Areas.Logic, AreaHeaderPolicy.LogicApiMinimal);

        var cspReportLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CspReport");
        app.Use(async (context, next) =>
        {
            if (CspReportEndpoint.Matches(context))
            {
                await CspReportEndpoint.HandleAsync(context, cspReportLogger).ConfigureAwait(false);
                return;
            }

            // Webhook routes accept up to 50 MiB of files: Kestrel's body limit is raised before authentication,
            // which may read the form (Genesis resolving the tenant).
            WebhookBodySizeLimit.Apply(context);
            await next(context).ConfigureAwait(false);
        });

        return app;
    }

    /// <summary>
    /// The Genesis notification hub at <see cref="NotificationHubPath"/>. Its display name contains "Controller", so
    /// Genesis's tenant validation covers it (design §7.1). A connection is closed when its token expires.
    /// <see cref="RootConsoleApiAttribute"/>: the console's notification bell connects with the plain root token on the
    /// console pages; a connection only ever subscribes for the caller's own user (NotificationHubHandler).
    /// </summary>
    public static IEndpointConventionBuilder MapLogicNotificationHub(this WebApplication app) =>
        app.MapHub<NotificationHub>(NotificationHubPath, options => options.CloseOnAuthenticationExpiration = true)
            .WithDisplayName("Controller/notificationHub")
            .WithMetadata(new RootConsoleApiAttribute());
}
