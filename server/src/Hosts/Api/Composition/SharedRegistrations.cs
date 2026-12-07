using Blocks.DataAccess;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Jobs;
using Blocks.Distributed;
using Blocks.Extensions.DependencyInjection;
using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Secrets;

namespace Api.Composition;

/// <summary>Registers the release driver (blocks-release's in-process driver, <c>SeliseBlocks.ReleaseDriver.OS</c>).</summary>
public interface IReleaseDriverRegistration
{
    Task RegisterAsync(IServiceCollection services, VaultType vaultType);
}

/// <summary>
/// The real release driver: reads <c>CloudBuildSecret</c> from Key Vault (not the secret document) and registers
/// <c>IReleaseDriverService</c> with blocks-release's services.
/// </summary>
public sealed class BlocksReleaseDriverRegistration : IReleaseDriverRegistration
{
    public Task RegisterAsync(IServiceCollection services, VaultType vaultType) =>
        services.RegisterBlocksReleaseServicesAsync(vaultType);
}

/// <summary>
/// Registrations every area shares, made once for the Api (design §7.3): data access, built-in notifications,
/// secrets, the distributed primitives and the release driver.
/// </summary>
public static class SharedRegistrations
{
    /// <summary>The release driver registration; tests replace it with a fake before the host is built.</summary>
    internal static IReleaseDriverRegistration ReleaseDriver { get; set; } = new BlocksReleaseDriverRegistration();

    /// <param name="vaultType">The vault Program resolved (<c>ApplicationConfigurations.ResolveVaultType</c>).</param>
    public static void AddShared(IServiceCollection services, IConfiguration configuration, VaultType vaultType)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBlocksDataAccessOnce();

        // Built-in notifications (os-*) go through the Genesis publisher.
        services.AddBlocksNotifications();

        // Scoped internally: these read the request-scoped BlocksContext, so a singleton
        // registration would serve the first caller's tenant to everyone afterwards.
        services.AddBlocksSecrets();

        // The shared import and export helper (story #258). Scoped, it uses ISecretService.
        services.AddDataTransfer(configuration);
        // Its job history and start service (story #258); the jobs themselves run in the Worker's logic part.
        services.AddDataTransferJobs();

        services.AddBlocksDistributed();

        // Once for the whole Api (data registered it a second time; design §7.3). Startup code, no sync context.
        ReleaseDriver.RegisterAsync(services, vaultType).GetAwaiter().GetResult();
    }
}
