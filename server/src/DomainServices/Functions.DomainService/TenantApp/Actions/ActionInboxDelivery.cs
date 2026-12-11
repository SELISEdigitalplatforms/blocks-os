using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Actions
{
    /// <summary>What happened to one Action inbox item.</summary>
    public enum InboxDeliveryResult
    {
        Written,
        /// <summary>An earlier delivery of the same event already wrote it (same idempotency key).</summary>
        Duplicate,
        /// <summary>The inbox is at <see cref="FunctionAppConstants.InboxMaxLength"/>; dropped.</summary>
        InboxFull,
        /// <summary>Every try failed; dropped (the bus would not redeliver it).</summary>
        Failed,
    }

    /// <summary>Puts one Action item in the tenant inbox: size cap, write once per idempotency key, short local retries.</summary>
    public interface IActionInboxDelivery
    {
        /// <summary>Never throws for a Redis failure: the result says what happened (cancellation still throws).</summary>
        Task<InboxDeliveryResult> DeliverAsync(string tenantId, InboxItem item, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Counters of the Action inbox writes (names only; no tenant data or payload). Meter <c>Blocks.Os.FunctionInbox</c>.
    /// </summary>
    public static class FunctionInboxMetrics
    {
        public const string MeterName = "Blocks.Os.FunctionInbox";
        private static readonly Meter Meter = new(MeterName);

        /// <summary>An item lost after every try.</summary>
        public static readonly Counter<long> WriteFailed = Meter.CreateCounter<long>("fn_inbox_write_failed");

        /// <summary>A write that failed and was tried again.</summary>
        public static readonly Counter<long> WriteRetried = Meter.CreateCounter<long>("fn_inbox_write_retried");

        /// <summary>An item dropped because the tenant inbox is full.</summary>
        public static readonly Counter<long> DroppedFull = Meter.CreateCounter<long>("fn_inbox_dropped_full");

        /// <summary>A second delivery of an item already written.</summary>
        public static readonly Counter<long> Duplicate = Meter.CreateCounter<long>("fn_inbox_duplicate_skipped");
    }

    /// <inheritdoc cref="IActionInboxDelivery"/>
    /// <remarks>
    /// Genesis completes a message even when its consumer throws (and the Service Bus worker dead-letters it), so a
    /// failed write is never redelivered: it is retried here, a few times, then counted and logged. Retrying is safe:
    /// the pods dedupe on the idempotency key.
    /// </remarks>
    public sealed class ActionInboxDelivery(ITenantInboxWriter inbox, ILogger<ActionInboxDelivery> logger, TimeProvider? clock = null) : IActionInboxDelivery
    {
        /// <summary>The waits before each retry: 4 tries in at most about 4 seconds.</summary>
        public static readonly TimeSpan[] RetryDelays = [TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

        private readonly TimeProvider _clock = clock ?? TimeProvider.System;

        public async Task<InboxDeliveryResult> DeliverAsync(string tenantId, InboxItem item, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(item);
            var claimed = false;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (!claimed)
                    {
                        if (!await inbox.HasRoomAsync(tenantId, cancellationToken)) return Full(tenantId, item);
                        if (!await inbox.ClaimAsync(tenantId, item.IdempotencyKey, cancellationToken)) return Duplicate();
                        claimed = true;
                    }
                    await inbox.WriteAsync(tenantId, item, cancellationToken);
                    return InboxDeliveryResult.Written;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (attempt >= RetryDelays.Length) return await FailedAsync(tenantId, item, claimed, ex);
                    FunctionInboxMetrics.WriteRetried.Add(1);
                    await Task.Delay(RetryDelays[attempt], _clock, cancellationToken);
                }
            }
        }

        private InboxDeliveryResult Full(string tenantId, InboxItem item)
        {
            FunctionInboxMetrics.DroppedFull.Add(1);
            logger.LogWarning("The function inbox of tenant {TenantId} is full ({Max} items); item {RequestId} for function {FunctionId} dropped",
                tenantId, FunctionAppConstants.InboxMaxLength, item.RequestId, item.FunctionId);
            return InboxDeliveryResult.InboxFull;
        }

        private static InboxDeliveryResult Duplicate()
        {
            FunctionInboxMetrics.Duplicate.Add(1);
            return InboxDeliveryResult.Duplicate;
        }

        private async Task<InboxDeliveryResult> FailedAsync(string tenantId, InboxItem item, bool claimed, Exception ex)
        {
            // Give the marker back so a later delivery of the same event can still write it.
            if (claimed) await inbox.ReleaseAsync(tenantId, item.IdempotencyKey, CancellationToken.None);
            FunctionInboxMetrics.WriteFailed.Add(1);
            logger.LogError(ex, "Item {RequestId} for function {FunctionId} could not be put in the inbox of tenant {TenantId} after {Tries} tries; dropped",
                item.RequestId, item.FunctionId, tenantId, RetryDelays.Length + 1);
            return InboxDeliveryResult.Failed;
        }
    }
}
