using Blocks.Genesis;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Hosting.Configuration;

namespace Lmt.ManagedService.Worker;

/// <summary>blocks-lmt-managedservice-worker: per-service log and trace consumers (no Genesis queue bindings).</summary>
public sealed class Program : IWorkerHost
{
    public static string ServiceName => "blocks-lmt-managedservice-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        await CreateHostBuilder(args, secret).Build().RunAsync();
    }

    private static readonly LmtManagedServiceWorkerPart Part = new();

    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        Part.CreateMessageConfiguration(secret);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Os))
            .ConfigureServices((context, services) =>
            {
                Part.AddServices(services, context.Configuration, secret);
                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, Part.CreateMessageConfiguration(secret));
            });
}
