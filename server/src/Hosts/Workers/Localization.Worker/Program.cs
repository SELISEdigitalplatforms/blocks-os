using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Utilities;
using Localization.Worker.Consumers;

namespace Localization.Worker;

/// <summary>
/// blocks-localization-worker: UILM publishing, import/export, translation, environment data migration, glossary
/// re-checks and UILM maintenance (7 queues, 9 consumers, as the old worker).
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old localization worker: logs and health-ping rows keep their name.</summary>
    public static string ServiceName => "blocks-localization-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);
        // The AI credentials from the vault, read once and passed in (no lazy vault load at first use).
        var localizationSecret = await LocalizationSecret.ProcessBlocksSecret(vaultType);

        await CreateHostBuilder(args, secret, null, localizationSecret).Build().RunAsync();
    }

    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        new LocalizationWorkerPart().CreateMessageConfiguration(secret);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        CreateHostBuilder(args, secret, workerSetup, localizationSecret: null);

    /// <param name="localizationSecret">The secret read at startup; tests pass none (a fake the services never read).</param>
    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup, ILocalizationSecret? localizationSecret)
    {
        var part = new LocalizationWorkerPart(localizationSecret);
        return Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Localization))
            .ConfigureServices((context, services) =>
            {
                part.AddServices(services, context.Configuration, secret);
                // PublishScheduleCommand is shared with the logic worker: here the UILM maintenance handler takes it.
                services.AddSingleton<IConsumer<PublishScheduleCommand>, UilmMaintenanceConsumer>();

                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, part.CreateMessageConfiguration(secret));
            });
    }
}
