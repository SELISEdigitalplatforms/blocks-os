using System.Text.Json;
using System.Threading.Channels;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>
    /// Worker only: listens to the Blocks tenant update channel (<c>tenant::updates</c>, which every project change publishes
    /// through <c>ITenants.UpdateTenantVersionAsync</c>) and refreshes that project's function app snapshot
    /// (<see cref="ITenantSnapshotRefresher"/>). A change of the root project refreshes every function app tenant, since each
    /// snapshot carries the root key. Several Workers do the same work; the refresher only changes what differs. A failed
    /// refresh is tried again; one that still fails is logged and healed by the next change or the next Worker start.
    /// </summary>
    public sealed class TenantUpdateSubscriber(
        ICacheClient cache, ITenantSnapshotRefresher refresher, IFunctionAppTenantRepository tenants, IConfiguration configuration, ILogger<TenantUpdateSubscriber> logger) : BackgroundService
    {
        public const string Channel = "tenant::updates";
        private const int Tries = 3;
        private readonly Channel<TenantCacheUpdateMessage> _queue = System.Threading.Channels.Channel.CreateBounded<TenantCacheUpdateMessage>(
            new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

        /// <summary>Waits between tries and before a refresh (the Genesis tenant cache handles the same message); tests set it to return at once.</summary>
        internal Func<TimeSpan, CancellationToken, Task> Pause { get; set; } = Task.Delay;

        internal TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(2);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        await cache.SubscribeAsync(Channel, (_, value) => Enqueue(value.ToString()));
                        break;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "Could not subscribe to the tenant update channel; retrying");
                        await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
                    }
                }

                await foreach (var update in _queue.Reader.ReadAllAsync(stoppingToken))
                {
                    await HandleAsync(update, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Stopping.
            }
        }

        /// <summary>Puts a channel message in the queue; anything that is not an upsert of a project is ignored.</summary>
        internal void Enqueue(string payload)
        {
            TenantCacheUpdateMessage? update;
            try
            {
                update = JsonSerializer.Deserialize<TenantCacheUpdateMessage>(payload);
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "A tenant update message could not be read; ignored");
                return;
            }

            if (update is { Tenant: not null } && update.Action == Blocks.Genesis.Tenants.TenantCacheUpdateActionUpsert) _queue.Writer.TryWrite(update);
        }

        internal async Task HandleAsync(TenantCacheUpdateMessage update, CancellationToken cancellationToken)
        {
            var project = update.Tenant!;
            await Pause(Settle, cancellationToken);
            var ids = string.Equals(project.TenantId, configuration["RootTenantId"], StringComparison.Ordinal)
                ? await tenants.ListTenantIdsAsync(cancellationToken)
                : [project.TenantId];
            foreach (var id in ids)
            {
                await RefreshWithRetryAsync(id, string.Equals(id, project.TenantId, StringComparison.Ordinal) ? project : null, cancellationToken);
            }
        }

        private async Task RefreshWithRetryAsync(string tenantId, Tenant? project, CancellationToken cancellationToken)
        {
            for (var attempt = 1; attempt <= Tries; attempt++)
            {
                try
                {
                    await refresher.RefreshAsync(tenantId, project, cancellationToken);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (attempt == Tries)
                    {
                        logger.LogError(ex, "The function app snapshot of tenant {TenantId} could not be refreshed after a project change", tenantId);
                        return;
                    }

                    await Pause(TimeSpan.FromSeconds(2 * attempt), cancellationToken);
                }
            }
        }
    }
}
