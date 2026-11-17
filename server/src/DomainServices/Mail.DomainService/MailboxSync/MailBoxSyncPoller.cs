using Blocks.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails.Strategies;

namespace Mail.DomainService.MailboxSync
{
    /// <summary>
    /// Polls every inbound mailbox of every tenant (the old MailBoxSyncService <c>Worker</c>), safe to run with
    /// several replicas (design §9.2).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each mailbox is synced under its own Redis lock, <c>mailboxsync:{tenantId}:{configId}</c>, taken for
    /// <see cref="LockTtl"/> (5 min) and extended every <see cref="LockExtendInterval"/> (1 min) while the pass runs.
    /// A mailbox whose lock another replica holds is skipped; so is every mailbox while Redis does not answer: the
    /// next tick tries again, nothing is synced unlocked. A pass whose lock cannot be extended is cancelled, and stops
    /// before its next message.
    /// </para>
    /// <para>
    /// The lock keeps replicas apart; the partial unique index (<see cref="InboundMailIndex"/>) is what still keeps
    /// a tenant from storing a mail twice when the lock is lost part way through a message, or when the old
    /// MailBoxSyncService runs alongside during the switch-over.
    /// </para>
    /// </remarks>
    public class MailBoxSyncPoller : BackgroundService
    {
        private const int DefaultPollIntervalSeconds = 30;
        private const int DefaultLockTtlSeconds = 5 * 60;
        private const int DefaultLockExtendSeconds = 60;

        private readonly IMailBoxSyncRepository _mailRepository;
        private readonly IInboundMailPollerRegistry _pollerRegistry;
        private readonly IDistributedLock _distributedLock;
        private readonly IInboundMailIndex _inboundMailIndex;
        private readonly ILogger<MailBoxSyncPoller> _logger;
        private readonly TimeSpan _pollInterval;

        public MailBoxSyncPoller(
            IMailBoxSyncRepository mailRepository,
            IInboundMailPollerRegistry pollerRegistry,
            IDistributedLock distributedLock,
            IInboundMailIndex inboundMailIndex,
            ILogger<MailBoxSyncPoller> logger,
            IConfiguration configuration)
        {
            _mailRepository = mailRepository;
            _pollerRegistry = pollerRegistry;
            _distributedLock = distributedLock;
            _inboundMailIndex = inboundMailIndex;
            _logger = logger;
            var seconds = configuration.GetValue("MailBoxSync:PollIntervalSeconds", DefaultPollIntervalSeconds);
            if (seconds <= 0)
            {
                seconds = DefaultPollIntervalSeconds;
            }
            _pollInterval = TimeSpan.FromSeconds(seconds);

            // Overridable for tests only; an extend interval that is not well inside the ttl would let the lock
            // expire mid-pass, so such a pair falls back to the designed one.
            var ttl = configuration.GetValue("MailBoxSync:LockTtlSeconds", DefaultLockTtlSeconds);
            var extend = configuration.GetValue("MailBoxSync:LockExtendSeconds", DefaultLockExtendSeconds);
            if (extend <= 0 || ttl < 2 * extend)
            {
                ttl = DefaultLockTtlSeconds;
                extend = DefaultLockExtendSeconds;
            }
            LockTtl = TimeSpan.FromSeconds(ttl);
            LockExtendInterval = TimeSpan.FromSeconds(extend);
        }

        /// <summary>The lock key of one mailbox (Blocks.Distributed stores it under its own key prefix).</summary>
        public static string LockKey(string tenantId, string configurationId) => $"mailboxsync:{tenantId}:{configurationId}";

        /// <summary>How long a mailbox lock lives in Redis without an extend: 5 minutes.</summary>
        internal TimeSpan LockTtl { get; }

        /// <summary>How often a held mailbox lock is extended: every minute.</summary>
        internal TimeSpan LockExtendInterval { get; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(_pollInterval);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await SyncAllTenantsAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unhandled error during mailbox sync cycle");
                }

                try
                {
                    if (!await timer.WaitForNextTickAsync(stoppingToken))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        /// <summary>One pass over every mailbox of every tenant.</summary>
        internal async Task SyncAllTenantsAsync(CancellationToken stoppingToken)
        {
            var tenants = await _mailRepository.GetTenantsAsync();

            foreach (var tenant in tenants)
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    return;
                }

                List<MailServerConfiguration> configs;
                try
                {
                    configs = await _mailRepository.GetImapConfigurationsAsync(tenant);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error loading inbound mail configurations for tenant '{TenantId}'", tenant.TenantId);
                    continue;
                }

                if (configs.Count == 0)
                {
                    // No inbound mailbox: nothing to sync, and no collection or index is created in its database.
                    continue;
                }

                await EnsureInboundIndexAsync(tenant.TenantId, stoppingToken);

                foreach (var config in configs)
                {
                    // Provider first, and a miss is a skip rather than a throw: a record for a
                    // provider with no inbound support must not stop the tenant's other
                    // configurations, and nothing is connected or read before this point.
                    if (!_pollerRegistry.TryResolve(config.Provider, out var poller))
                    {
                        _logger.LogWarning(
                            "Skipping inbound config '{ConfigId}' for tenant '{TenantId}': provider {Provider} has no inbound poller registered.",
                            config.ItemId,
                            tenant.TenantId,
                            config.Provider);
                        continue;
                    }

                    await SyncMailboxUnderLockAsync(poller, config, tenant.TenantId, stoppingToken);
                }
            }
        }

        private async Task EnsureInboundIndexAsync(string tenantId, CancellationToken stoppingToken)
        {
            try
            {
                await _inboundMailIndex.EnsureAsync(tenantId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Not settled (the database did not answer, no command error): tried again next pass. Command errors are
                // remembered by the index itself (one Warning per tenant per process). The lock still keeps
                // replicas apart meanwhile.
                _logger.LogWarning(ex, "Could not check the inbound mail index for tenant '{TenantId}'; this pass syncs without it.", tenantId);
            }
        }

        private async Task SyncMailboxUnderLockAsync(
            IInboundMailPoller poller, MailServerConfiguration config, string tenantId, CancellationToken stoppingToken)
        {
            var key = LockKey(tenantId, config.ItemId);

            // Null when another replica holds the mailbox or Redis does not answer: either way this mailbox waits
            // for the next tick and is never synced unlocked.
            await using var handle = await _distributedLock.TryAcquireAsync(key, LockTtl, stoppingToken);
            if (handle is null)
            {
                _logger.LogDebug(
                    "Skipping inbound config '{ConfigId}' for tenant '{TenantId}' this pass: its lock is held elsewhere or Redis is unavailable.",
                    config.ItemId,
                    tenantId);
                return;
            }

            using var pass = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            using var stopKeeping = new CancellationTokenSource();
            var keeper = KeepLockAsync(handle, key, config.ItemId, tenantId, pass, stopKeeping.Token);
            try
            {
                await poller.PollAsync(config, tenantId, pass.Token);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (pass.IsCancellationRequested)
            {
                // The keeper has logged why: the lock is lost, so the pass stopped. Another replica may take the
                // mailbox now; anything already stored is deduplicated by the index.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error syncing inbox for tenant '{TenantId}' using config '{ConfigId}'", tenantId, config.ItemId);
            }
            finally
            {
                await stopKeeping.CancelAsync();
                await keeper;
            }
        }

        /// <summary>Extends the mailbox lock every <see cref="LockExtendInterval"/>; cancels the pass when that fails.</summary>
        private async Task KeepLockAsync(
            ILockHandle handle, string key, string configId, string tenantId, CancellationTokenSource pass, CancellationToken stop)
        {
            try
            {
                while (true)
                {
                    await Task.Delay(LockExtendInterval, stop);
                    if (await handle.ExtendAsync(LockTtl))
                    {
                        continue;
                    }

                    _logger.LogWarning(
                        "Stopping the sync of inbound config '{ConfigId}' for tenant '{TenantId}': its lock {LockKey} could not be extended (lost or Redis unavailable).",
                        configId,
                        tenantId,
                        key);
                    await pass.CancelAsync();
                    return;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // The pass is over.
            }
            catch (Exception ex)
            {
                // Whatever went wrong, the lock can no longer be trusted to be extended: stop the pass.
                _logger.LogWarning(ex, "Stopping the sync of inbound config '{ConfigId}' for tenant '{TenantId}': keeping its lock {LockKey} failed.", configId, tenantId, key);
                await pass.CancelAsync();
            }
        }
    }
}
