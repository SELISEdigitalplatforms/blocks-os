using System.Globalization;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Runtime;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp.Logins
{
    /// <summary>
    /// Writes change signals to <c>fn:{t}:changes</c> (contract: fields type, name?, functionId?, version). An entry
    /// with an empty type makes every pod fetch its snapshot again; that is what config changes send. The tenant's
    /// snapshot in the Blocks Redis (<c>fnsys:snapshot:{t}</c>) is written first, so a pod that reacts to the signal
    /// finds the new data.
    /// </summary>
    public interface IFunctionAppChangeSignals
    {
        /// <summary>Config or secrets of the tenant changed: no payload, the pods re-bootstrap.</summary>
        Task ConfigChangedAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>The tenant logins were rotated: pods fetch bootstrap again whatever the version.</summary>
        Task LoginsRotatedAsync(string tenantId, long version, CancellationToken cancellationToken = default);

        /// <summary>One secret changed: pods drop its cached value.</summary>
        Task SecretChangedAsync(string tenantId, string name, long version, CancellationToken cancellationToken = default);
    }

    /// <summary>Change signal types of the contract.</summary>
    public static class ChangeSignalTypes
    {
        public const string LoginsRotated = "logins.rotated";
        public const string SecretChanged = "secret.changed";
    }

    /// <inheritdoc cref="IFunctionAppChangeSignals"/>
    public sealed class FunctionAppChangeSignals : IFunctionAppChangeSignals
    {
        private const string TypeField = "type";
        private const string VersionField = "version";

        private readonly ITenantRedis _redis;
        private readonly ITenantSnapshotPublisher _snapshots;

        public FunctionAppChangeSignals(ITenantRedis redis, ITenantSnapshotPublisher snapshots)
        {
            _redis = redis;
            _snapshots = snapshots;
        }

        public Task ConfigChangedAsync(string tenantId, CancellationToken cancellationToken = default)
            => AddAsync(tenantId, [new NameValueEntry(TypeField, string.Empty)], cancellationToken);

        public Task LoginsRotatedAsync(string tenantId, long version, CancellationToken cancellationToken = default)
            => AddAsync(tenantId,
            [
                new NameValueEntry(TypeField, ChangeSignalTypes.LoginsRotated),
                new NameValueEntry(VersionField, version.ToString(CultureInfo.InvariantCulture)),
            ], cancellationToken);

        public Task SecretChangedAsync(string tenantId, string name, long version, CancellationToken cancellationToken = default)
            => AddAsync(tenantId,
            [
                new NameValueEntry(TypeField, ChangeSignalTypes.SecretChanged),
                new NameValueEntry("name", name),
                new NameValueEntry(VersionField, version.ToString(CultureInfo.InvariantCulture)),
            ], cancellationToken);

        private async Task AddAsync(string tenantId, NameValueEntry[] fields, CancellationToken cancellationToken)
        {
            await _snapshots.PublishAsync(tenantId, cancellationToken);
            await _redis.Database().StreamAddAsync(
                FunctionAppConstants.ChangeStream(tenantId), fields,
                maxLength: FunctionAppConstants.ChangeStreamMaxLength, useApproximateMaxLength: true);
        }
    }
}
