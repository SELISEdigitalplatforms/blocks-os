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

/// <summary>Registers and starts the billing driver (blocks-billing's in-process driver, <c>SeliseBlocks.BillingDriver.OS</c>).</summary>
internal interface IBillingDriverRegistration
{
    Task RegisterAsync(IServiceCollection services, IConfiguration configuration);

    /// <summary>Billing's start-up, once the host is built and before it serves.</summary>
    Task StartAsync(IServiceProvider services);
}

/// <summary>
/// The real billing driver: registers billing and <c>IBillingDriverService</c>, on the database of <c>Billing:TenantId</c> (the
/// root project's tenant, the same value as <c>RootTenantId</c>). Without <c>Billing:TenantId</c> nothing is registered (billing
/// would otherwise use Genesis's default database and create its collections there): the billing endpoints then answer 503.
/// Start-up pings MongoDB and creates billing's workspaces; a failure there is logged and the Api still starts (billing's
/// calls then answer errors), so billing cannot take OS down.
/// </summary>
internal sealed partial class BlocksBillingDriverRegistration : IBillingDriverRegistration
{
    public const string TenantIdKey = "Billing:TenantId";

    /// <summary>True when <c>Billing:TenantId</c> is set, so billing is registered.</summary>
    public static bool IsConfigured(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration?[TenantIdKey]);

    public Task RegisterAsync(IServiceCollection services, IConfiguration configuration) =>
        IsConfigured(configuration) ? services.RegisterBlocksBillingServicesAsync(configuration) : Task.CompletedTask;

    public async Task StartAsync(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Billing.Driver");
        if (services.GetService<IServiceProviderIsService>()?.IsService(typeof(BillingDriver.IBillingDriverService)) != true)
        {
            LogNotConfigured(logger, TenantIdKey);
            return;
        }

        try
        {
            await services.StartBlocksBillingAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Billing must never stop OS from starting: any start-up failure is logged and the Api serves on.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogStartFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Key} is not set: billing is not registered and the billing endpoints answer 503.")]
    private static partial void LogNotConfigured(ILogger logger, string key);

    [LoggerMessage(Level = LogLevel.Error, Message = "Billing did not start; the Api serves without it and billing calls answer errors.")]
    private static partial void LogStartFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Registrations every area shares, made once for the Api (design §7.3): data access, built-in notifications,
/// secrets, the distributed primitives and the release and billing drivers.
/// </summary>
public static class SharedRegistrations
{
    /// <summary>The release driver registration; tests replace it with a fake before the host is built.</summary>
    internal static IReleaseDriverRegistration ReleaseDriver { get; set; } = new BlocksReleaseDriverRegistration();

    /// <summary>The billing driver registration; tests replace it with a fake before the host is built.</summary>
    internal static IBillingDriverRegistration Billing { get; set; } = new BlocksBillingDriverRegistration();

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

        // Billing in-process (IBillingDriverService), on the root project's database (Billing:TenantId). Program starts it
        // after the host is built (Billing.StartAsync).
        Billing.RegisterAsync(services, configuration).GetAwaiter().GetResult();
    }
}
