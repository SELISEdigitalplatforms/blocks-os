using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp
{
    /// <summary>
    /// Tells the tenant's running pods that its function settings changed: an entry with an empty type in
    /// <c>fn:{t}:changes</c> on the tenant Redis (contract: fields type, name?, functionId?, version). The pods then read
    /// their settings again from the Function BE, which reads them from <c>FunctionAppTenants</c>.
    /// </summary>
    public interface IFunctionAppChangeSignals
    {
        /// <summary>
        /// Config, readable secret names, paused functions or switches of the tenant changed. Best effort: the change is
        /// already saved, so a failed signal is logged, never thrown (pods read the settings again when they start).
        /// </summary>
        Task ConfigChangedAsync(string tenantId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppChangeSignals"/>
    public sealed class FunctionAppChangeSignals(ITenantRedis redis, ILogger<FunctionAppChangeSignals> logger) : IFunctionAppChangeSignals
    {
        public async Task ConfigChangedAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            try
            {
                await redis.Database().StreamAddAsync(
                    FunctionAppConstants.ChangeStream(tenantId), [new NameValueEntry("type", string.Empty)],
                    maxLength: FunctionAppConstants.ChangeStreamMaxLength, useApproximateMaxLength: true);
            }
            catch (Exception ex) when (ex is FunctionAppException or RedisException or TimeoutException)
            {
                logger.LogWarning(ex, "Function app change signal of tenant {TenantId} was not sent; running pods keep the old settings until they restart", tenantId);
            }
        }
    }
}
