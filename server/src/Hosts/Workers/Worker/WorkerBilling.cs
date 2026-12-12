using BillingDriver;
using Blocks.Extensions.DependencyInjection;

namespace Worker;

/// <summary>
/// Billing in the composed worker: the os part's project setup hook (<c>Os.Worker.ProjectBillingAdapter</c>) calls the
/// in-process billing driver. Registered beside the parts (not through an area view: billing reads its own <c>Billing:</c>
/// section of the root configuration), only when the os part runs and <c>Billing:TenantId</c> is set: billing works on the
/// database of <c>Billing:TenantId</c>, the root project's tenant (the same value as <c>RootTenantId</c>), and without it would
/// fall back to Genesis's default database. Unconfigured, the os part keeps the no-op hook. No billing background work runs
/// here: the billing worker does that.
/// </summary>
internal static partial class WorkerBilling
{
    public const string TenantIdKey = "Billing:TenantId";

    /// <summary>True when <c>Billing:TenantId</c> is set, so billing is registered.</summary>
    public static bool IsConfigured(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration?[TenantIdKey]);

    /// <summary>Registers billing and <see cref="IBillingDriverService"/> when configured. Startup code, no sync context.</summary>
    public static void Register(IServiceCollection services, IConfiguration configuration)
    {
        if (!IsConfigured(configuration)) return;
        services.RegisterBlocksBillingServicesAsync(configuration).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Billing's start-up (MongoDB ping, workspaces) once the host is built, when billing is registered. A failure is logged and
    /// the worker still starts: billing calls then fail and the project setup hook logs them; projects are set up regardless.
    /// </summary>
    public static async Task StartAsync(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<IServiceProviderIsService>()?.IsService(typeof(IBillingDriverService)) != true) return;

        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Billing.Driver");
        try
        {
            await services.StartBlocksBillingAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Billing must never stop the worker from starting: the failure is logged and the worker runs on.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogStartFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Billing did not start; the worker runs without it and new projects are not billed until it does.")]
    private static partial void LogStartFailed(ILogger logger, Exception exception);
}
