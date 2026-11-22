using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Os.Worker.Consumers.Webhooks;

namespace Os.Worker;

/// <summary>blocks-os-worker: Identifier, Configuration (notification propagation, email templates) and webhook consumers.</summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old os worker: logs and health-ping rows keep their name.</summary>
    public static string ServiceName => "blocks-os-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        await CreateHostBuilder(args, secret).Build().RunAsync();
    }

    private static readonly OsWorkerPart Part = new();

    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        Part.CreateMessageConfiguration(secret);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Os))
            .ConfigureServices((context, services) =>
            {
                Part.AddServices(services, context.Configuration, secret);
                // BlocksAction is shared with the logic worker: here the webhook handler takes it.
                services.AddSingleton<IConsumer<BlocksAction>, WebhookActionConsumer>();

                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, Part.CreateMessageConfiguration(secret));
            });
}
