using Blocks.Genesis;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp.RunGrants
{
    /// <summary>
    /// Worker only: reads the run grant requests of the service door from the Blocks Redis stream with the consumer
    /// group <c>os</c>, takes over entries another replica left pending for more than 30 seconds (XAUTOCLAIM), and
    /// hands each to <see cref="RunGrantBusHandler"/>. SE.Redis has no blocking read, so it polls; a failed round waits
    /// and retries, it never stops the host.
    /// </summary>
    public sealed class RunGrantBusConsumer(ICacheClient cache, RunGrantBusHandler handler, ILogger<RunGrantBusConsumer> logger) : BackgroundService
    {
        private const int BatchSize = 20;

        // Settable so tests need not wait.
        internal TimeSpan IdlePoll { get; set; } = TimeSpan.FromMilliseconds(100);
        internal TimeSpan ClaimEvery { get; set; } = TimeSpan.FromSeconds(10);
        internal TimeSpan ClaimIdle { get; set; } = RunGrantBus.ClaimIdle;
        internal TimeSpan FailureWait { get; set; } = TimeSpan.FromSeconds(2);

        private readonly string _consumer = $"os-{Environment.MachineName}-{Guid.NewGuid():N}";

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var groupReady = false;
            var lastClaim = DateTimeOffset.MinValue;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var database = cache.CacheDatabase();
                    if (!groupReady)
                    {
                        await EnsureGroupAsync(database);
                        groupReady = true;
                    }

                    var served = await ReadAsync(database, stoppingToken);
                    if (DateTimeOffset.UtcNow - lastClaim >= ClaimEvery)
                    {
                        lastClaim = DateTimeOffset.UtcNow;
                        served += await ClaimAsync(database, stoppingToken);
                    }

                    if (served == 0) await Task.Delay(IdlePoll, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // A flushed Redis loses the group: create it again next round.
                    groupReady = false;
                    logger.LogWarning(ex, "The run grant consumer round failed; retrying");
                    await WaitAsync(FailureWait, stoppingToken);
                }
            }
        }

        private static async Task EnsureGroupAsync(IDatabase database)
        {
            try
            {
                await database.StreamCreateConsumerGroupAsync(RunGrantBus.RequestStream, RunGrantBus.Group, "0-0", createStream: true);
            }
            catch (RedisServerException ex) when (ex.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
            {
                // The group exists already (another replica made it).
            }
        }

        private async Task<int> ReadAsync(IDatabase database, CancellationToken cancellationToken)
        {
            var entries = await database.StreamReadGroupAsync(RunGrantBus.RequestStream, RunGrantBus.Group, _consumer, ">", BatchSize);
            await Task.WhenAll(entries.Select(e => handler.HandleAsync(database, e, cancellationToken)));
            return entries.Length;
        }

        private async Task<int> ClaimAsync(IDatabase database, CancellationToken cancellationToken)
        {
            var claimed = await database.StreamAutoClaimAsync(
                RunGrantBus.RequestStream, RunGrantBus.Group, _consumer, (long)ClaimIdle.TotalMilliseconds, "0-0", BatchSize);
            await Task.WhenAll(claimed.ClaimedEntries.Select(e => handler.HandleAsync(database, e, cancellationToken)));
            foreach (var deleted in claimed.DeletedIds)
            {
                // The entry was trimmed away while pending: nothing to serve.
                await database.StreamAcknowledgeAsync(RunGrantBus.RequestStream, RunGrantBus.Group, deleted);
            }
            return claimed.ClaimedEntries.Length;
        }

        private static async Task WaitAsync(TimeSpan time, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(time, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Stopping.
            }
        }
    }
}
