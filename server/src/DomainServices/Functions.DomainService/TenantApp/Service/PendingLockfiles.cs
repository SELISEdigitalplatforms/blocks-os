using Blocks.Genesis;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>A lockfile a deploy result announced but OS could not fetch yet (root database; one per tenant, a newer deploy replaces it).</summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionAppPendingLockfileEntity
    {
        [BsonId] public string TenantId { get; set; } = string.Empty;
        public string DeployId { get; set; } = string.Empty;
        public string? BuildId { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
    }

    public interface IPendingLockfileRepository
    {
        /// <summary>Saves it; a pending lockfile of the same tenant (an older deploy) is replaced.</summary>
        Task SetAsync(FunctionAppPendingLockfileEntity pending, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<FunctionAppPendingLockfileEntity>> ListAsync(CancellationToken cancellationToken = default);

        /// <summary>Removes the tenant's pending lockfile; with <paramref name="deployId"/> only when it is still that deploy's.</summary>
        Task DeleteAsync(string tenantId, string? deployId = null, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IPendingLockfileRepository"/>
    public sealed class PendingLockfileRepository(IDbContextProvider db) : IPendingLockfileRepository
    {
        private IMongoCollection<FunctionAppPendingLockfileEntity> Collection() => db.GetCollection<FunctionAppPendingLockfileEntity>(FunctionAppConstants.PendingLockfilesCollection);

        public Task SetAsync(FunctionAppPendingLockfileEntity pending, CancellationToken cancellationToken = default)
            => Collection().ReplaceOneAsync(p => p.TenantId == pending.TenantId, pending, new ReplaceOptions { IsUpsert = true }, cancellationToken);

        public async Task<IReadOnlyList<FunctionAppPendingLockfileEntity>> ListAsync(CancellationToken cancellationToken = default)
            => await Collection().Find(Builders<FunctionAppPendingLockfileEntity>.Filter.Empty).ToListAsync(cancellationToken);

        public Task DeleteAsync(string tenantId, string? deployId = null, CancellationToken cancellationToken = default)
            => Collection().DeleteOneAsync(p => p.TenantId == tenantId && (deployId == null || p.DeployId == deployId), cancellationToken);
    }

    /// <summary>
    /// Worker only: every minute, tries again the lockfiles a deploy result announced and OS could not fetch (the service was
    /// down, or the hash did not match). Stores the lockfile when it fetches and checks out; gives up after 24 hours with a
    /// warning. A tenant whose lockfile became newer meanwhile is left alone.
    /// </summary>
    public sealed class PendingLockfileRetryService(IPendingLockfileRepository pending, IDeployLockfileService lockfiles, ILogger<PendingLockfileRetryService> logger, TimeProvider? clock = null) : BackgroundService
    {
        public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);
        private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
        private readonly TimeProvider _clock = clock ?? TimeProvider.System;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(Every, _clock);
            try
            {
                do
                {
                    try
                    {
                        await RunOnceAsync(stoppingToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "The pending lockfile pass failed; trying again next minute");
                    }
                }
                while (await timer.WaitForNextTickAsync(stoppingToken));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Stopping.
            }
        }

        /// <summary>One pass over the pending lockfiles; returns how many were stored.</summary>
        internal async Task<int> RunOnceAsync(CancellationToken cancellationToken)
        {
            var stored = 0;
            foreach (var item in await pending.ListAsync(cancellationToken))
            {
                if (_clock.GetUtcNow().UtcDateTime - item.CreatedAt > GiveUpAfter)
                {
                    logger.LogWarning("Giving up the lockfile of deploy {DeployId} of tenant {TenantId} after 24 hours", item.DeployId, item.TenantId);
                    await pending.DeleteAsync(item.TenantId, item.DeployId, cancellationToken);
                    continue;
                }

                if (await TryStoreAsync(item, cancellationToken)) stored++;
            }
            return stored;
        }

        private async Task<bool> TryStoreAsync(FunctionAppPendingLockfileEntity item, CancellationToken cancellationToken)
        {
            try
            {
                await lockfiles.StoreAsync(item.TenantId, item.DeployId, item.BuildId, item.Sha256, tries: 1, cancellationToken);
                await pending.DeleteAsync(item.TenantId, item.DeployId, cancellationToken);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The lockfile of deploy {DeployId} of tenant {TenantId} is still pending", item.DeployId, item.TenantId);
                return false;
            }
        }
    }
}
