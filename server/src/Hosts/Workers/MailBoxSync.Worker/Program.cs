using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;

namespace MailBoxSync.Worker;

/// <summary>
/// blocks-logic-mailboxsync: polls every inbound mailbox of every tenant and stores new mail (the old logic
/// MailBoxSyncService). No HTTP: the SES event endpoint moves to the Api's logic area.
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old MailBoxSyncService: logs and health-ping rows keep their name.</summary>
    public static string ServiceName => "blocks-logic-mailboxsync";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        Console.WriteLine($"Using Genesis vault type: {vaultType}");
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        await CreateHostBuilder(args, secret).Build().RunAsync();
    }

    private static readonly MailBoxSyncWorkerPart Part = new();

    /// <summary>The old service's message configuration, verbatim: it only sends (the email trigger), it consumes nothing.</summary>
    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        Part.CreateMessageConfiguration(secret);

    /// <summary>
    /// What production hands the message configuration to: Genesis <c>ConfigureServices</c>, as the old service did,
    /// and not <c>ConfigureWorker</c>. ConfigureWorker would also start a message worker on every logic queue in the
    /// configuration, taking messages this host has no consumer for away from Logic.Worker.
    /// </summary>
    public static Action<IServiceCollection, MessageConfiguration> GenesisSetup { get; } = ApplicationConfigurations.ConfigureServices;

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Logic))
            .ConfigureServices((context, services) =>
            {
                Part.AddServices(services, context.Configuration, secret);

                (workerSetup ?? GenesisSetup)(services, Part.CreateMessageConfiguration(secret));
            });
}
