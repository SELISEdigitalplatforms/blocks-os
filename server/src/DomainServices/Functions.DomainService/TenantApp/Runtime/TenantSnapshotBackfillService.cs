using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>
    /// Worker only: at start, brings the snapshot of every Function App tenant up to date (<see cref="ITenantSnapshotRefresher"/>: a missing one is written, one whose content differs from the project now gets a raised version), so a
    /// tenant that was set up before snapshots moved to Redis, or whose key was lost, has one. Safe to run on every replica
    /// and every start. A pass that left tenants out is
    /// repeated a few times (Redis or the database may still be coming up); it never stops the host.
    /// </summary>
    public sealed class TenantSnapshotBackfillService(IFunctionAppTenantRepository tenants, ITenantSnapshotRefresher refresher, ILogger<TenantSnapshotBackfillService> logger) : BackgroundService
    {
        private const int MaxPasses = 8;
        private static readonly TimeSpan PassGap = TimeSpan.FromSeconds(15);

        /// <summary>Waits between passes; tests set it to return at once.</summary>
        internal Func<TimeSpan, CancellationToken, Task> Pause { get; set; } = Task.Delay;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Stopping.
            }
        }

        /// <summary>Passes until every tenant is done or <see cref="MaxPasses"/> passes ran; returns the tenants still without a snapshot.</summary>
        internal async Task<int> RunAsync(CancellationToken cancellationToken)
        {
            var left = -1;
            for (var pass = 1; pass <= MaxPasses; pass++)
            {
                left = await PassAsync(cancellationToken);
                if (left == 0) return 0;
                if (pass < MaxPasses) await Pause(PassGap * pass, cancellationToken);
            }
            logger.LogError("Function app snapshot backfill left {Left} tenants without a snapshot after {Passes} passes", left, MaxPasses);
            return left;
        }

        private async Task<int> PassAsync(CancellationToken cancellationToken)
        {
            IReadOnlyList<string> ids;
            try
            {
                ids = await tenants.ListTenantIdsAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Function app snapshot backfill could not list the tenants");
                return 1;
            }

            int failed = 0, written = 0;
            foreach (var tenantId in ids)
            {
                try
                {
                    if (await refresher.RefreshAsync(tenantId, null, cancellationToken)) written++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    logger.LogWarning(ex, "Function app snapshot of tenant {TenantId} was not written", tenantId);
                }
            }

            logger.LogInformation("Function app snapshot backfill: {Total} tenants, {Written} written, {Failed} failed", ids.Count, written, failed);
            return failed;
        }
    }
}
