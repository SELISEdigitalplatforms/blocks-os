using System.Globalization;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp.Actions
{
    /// <summary>
    /// Writes to the tenant inbox stream <c>fn:{t}:in</c> (the pods read it with group fn-workers) on the tenant Redis.
    /// The writer login must allow <c>XADD</c>; <c>XLEN</c> (the size cap) and <c>SET</c>/<c>DEL</c> on
    /// <c>fn:{t}:idem:q:*</c> (write once) are used when the login allows them, else skipped with one warning.
    /// </summary>
    public interface ITenantInboxWriter
    {
        /// <summary>Adds one item (<c>XADD</c>). Throws when Redis fails.</summary>
        Task WriteAsync(string tenantId, InboxItem item, CancellationToken cancellationToken = default);

        /// <summary>
        /// False when the inbox holds <see cref="FunctionAppConstants.InboxMaxLength"/> items or more. True when the
        /// login may not read the length (no cap until the ACL allows <c>XLEN</c>). Throws when Redis fails.
        /// </summary>
        Task<bool> HasRoomAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Takes the write-once marker of <paramref name="idempotencyKey"/> (<c>SET NX EX</c>): false when an earlier
        /// delivery took it. True when the login may not set it (no dedupe here; the pods still dedupe). Throws when Redis fails.
        /// </summary>
        Task<bool> ClaimAsync(string tenantId, string idempotencyKey, CancellationToken cancellationToken = default);

        /// <summary>Gives the marker back after a write that failed, so a later delivery can write. Never throws.</summary>
        Task ReleaseAsync(string tenantId, string idempotencyKey, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ITenantInboxWriter"/>
    public sealed class TenantInboxWriter(ITenantRedis redis, ILogger<TenantInboxWriter> logger, TimeProvider? clock = null) : ITenantInboxWriter
    {
        private readonly TimeProvider _clock = clock ?? TimeProvider.System;
        private int _lengthDenied;
        private int _claimDenied;

        public Task WriteAsync(string tenantId, InboxItem item, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(item);
            List<NameValueEntry> fields =
            [
                new("type", item.Type),
                new("functionId", item.FunctionId),
                new("payload", item.Payload),
                new("attempt", "0"),
                new("enqueuedAt", _clock.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
                new("idempotencyKey", item.IdempotencyKey),
                new("requestId", item.RequestId),
            ];
            if (item.Sender is not null) fields.Add(new("sender", item.Sender));
            if (item.Grant is not null && item.SenderSig is not null)
            {
                fields.Add(new("grant", item.Grant));
                fields.Add(new("senderSig", item.SenderSig));
            }
            return redis.Database().StreamAddAsync(FunctionAppConstants.InboxStream(tenantId), [.. fields]);
        }

        public async Task<bool> HasRoomAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            try
            {
                return await redis.Database().StreamLengthAsync(FunctionAppConstants.InboxStream(tenantId)) < FunctionAppConstants.InboxMaxLength;
            }
            catch (RedisServerException ex) when (IsNoPermission(ex))
            {
                WarnOnce(ref _lengthDenied, "XLEN");
                return true;
            }
        }

        public async Task<bool> ClaimAsync(string tenantId, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            try
            {
                return await redis.Database().StringSetAsync(
                    FunctionAppConstants.InboxOnceKey(tenantId, idempotencyKey), "1", FunctionAppConstants.InboxOnceTtl, When.NotExists);
            }
            catch (RedisServerException ex) when (IsNoPermission(ex))
            {
                WarnOnce(ref _claimDenied, "SET");
                return true;
            }
        }

        public async Task ReleaseAsync(string tenantId, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            try
            {
                // Plain DEL (the client's KeyDelete may send UNLINK, which the writer login is not asked to have).
                await redis.Database().ExecuteAsync("DEL", (RedisKey)FunctionAppConstants.InboxOnceKey(tenantId, idempotencyKey));
            }
            catch (Exception ex) when (ex is RedisException or FunctionAppException)
            {
                // The marker expires by itself (InboxOnceTtl); until then a redelivery of this item is skipped.
                logger.LogWarning("The write-once marker of an inbox item in tenant {TenantId} could not be removed ({ErrorType})", tenantId, ex.GetType().Name); // NOSONAR S6667 — type only: the message can quote the key
            }
        }

        private static bool IsNoPermission(RedisServerException ex) => ex.Message.StartsWith("NOPERM", StringComparison.Ordinal);

        private void WarnOnce(ref int flag, string command)
        {
            if (Interlocked.Exchange(ref flag, 1) == 0)
                logger.LogWarning("The function app writer login may not run {Command}; it is skipped until the Redis ACL allows it (docs/devops-handoff.md)", command);
        }
    }
}
