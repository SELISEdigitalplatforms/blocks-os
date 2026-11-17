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

    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) => new();

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Os))
            .ConfigureServices(services =>
            {
                services.AddHttpClient();
                services.AddHostedService<LmtWorker>();
                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, CreateMessageConfiguration(secret));
            });
}
