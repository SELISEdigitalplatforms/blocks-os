using Api.Composition.BillingGuard;
using Blocks.Billing;
using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Workers;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Utilities;

namespace Worker;

/// <summary>
/// blocks-os-net-react-worker: the os, data, localization, scheduler, mailboxsync, monitor and logic workers in one
/// process (design §1). <c>Worker:Modules</c> (comma list, empty = all) picks the parts that run (§2). The secret document
/// is loaded without an area, as the Api does, and each part reads its area's view (§4).
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>One name for the process: logs, the Genesis secrets bootstrap and the health-ping row (design §5).</summary>
    public static string ServiceName => "blocks-os-net-react-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        // The data and localization vault secrets, read once here and passed in (as the old data and localization
        // workers did). Genesis has set up its Serilog logger above; missing vault values are reported there by name.
        using var startupLogs = new Serilog.Extensions.Logging.SerilogLoggerFactory();
        var cloudBuildSecret = await CloudBuildSecret.ProcessBlocksSecret(
            vaultType, startupLogs.CreateLogger(typeof(CloudBuildSecret).FullName!));
        var localizationSecret = await LocalizationSecret.ProcessBlocksSecret(vaultType);

        var host = Build(args, secret, workerSetup: null, cloudBuildSecret, localizationSecret).Build();
        // Billing's start-up (when the os, the logic or the localization part runs), once, before the host runs; a failure is logged, not fatal.
        await WorkerBilling.StartAsync(host.Services).ConfigureAwait(false);
        await host.RunAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Every part's subscriptions, merged (what the host binds when <c>Worker:Modules</c> is unset: several parts have
    /// handlers, so on RabbitMQ the parts run side by side, each in its own lane).
    /// </summary>
    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        WorkerComposition.CreateMessageConfiguration(WorkerComposition.Parts, secret, partLanes: true);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Build(args, secret, workerSetup, cloudBuildSecret: null, localizationSecret: null);

    private static IHostBuilder Build(
        string[] args,
        IBlocksSecret secret,
        Action<IServiceCollection, MessageConfiguration>? workerSetup,
        ICloudBuildSecret? cloudBuildSecret,
        ILocalizationSecret? localizationSecret) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) =>
            {
                // The old data worker called ConfigureWorkerEnv on its own builder, which also initializes Genesis's LMT
                // settings (Lmt:MaxRetries, ...). Here it gets a builder of its own, so the host's source order stays the
                // default one (environment variables over appsettings files) for every part.
                ApplicationConfigurations.ConfigureWorkerEnv(new ConfigurationBuilder(), args);
                builder.AddServiceSecretDocument(secret);
            })
            .ConfigureServices((context, services) =>
            {
                // Member access check mode (Off unless set) from the secret document or appsettings, as the Api does; a pod
                // environment variable still wins. Before the services: Genesis reads it when the settings are resolved, and
                // the invitation consumer creates rows with or without FeatureGrants by it (SPEC37 §6.4, H17).
                MemberAccessModeSetting.Apply(context.Configuration);

                var modules = WorkerModules.Parse(context.Configuration[WorkerModules.SectionKey], WorkerComposition.Modules);
                var parts = WorkerComposition.Select(WorkerComposition.Create(cloudBuildSecret, localizationSecret), modules);
                var areas = new AreaConfiguration(context.Configuration);

                var composed = WorkerComposition.AddServices(services, parts, areas, secret);

                // Billing beside the parts, for the os part's project setup hook and the AI checks of the logic and localization parts, when
                // Billing:Enabled is true (WorkerBilling). The guard itself is always there: without billing it lets all through.
                if (parts.Any(p => p is Os.Worker.OsWorkerPart or Logic.Worker.LogicWorkerPart or Localization.Worker.LocalizationWorkerPart))
                {
                    WorkerBilling.Register(services, context.Configuration);
                }

                services.AddBillingGuard();
                // Bulk translations: each AI call asks billing first and counts as an AI credit.
                if (WorkerBilling.IsConfigured(context.Configuration)) services.MeterAssistant(checkFirst: true);

                // Last: Genesis builds its routing table from the services registered so far.
                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, composed.MessageConfiguration);
            });
}
