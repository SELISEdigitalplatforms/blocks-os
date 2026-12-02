using System.Globalization;
using Blocks.Genesis;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp.Logins
{
    /// <summary>
    /// Writes change signals to <c>fn:{t}:changes</c> (contract: fields type, name?, functionId?, version). An entry
    /// with an empty type makes every pod fetch bootstrap again; that is what config changes send.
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

        private readonly ICacheClient _cache;

        public FunctionAppChangeSignals(ICacheClient cache)
        {
            _cache = cache;
        }

        public Task ConfigChangedAsync(string tenantId, CancellationToken cancellationToken = default)
            => AddAsync(tenantId, [new NameValueEntry(TypeField, string.Empty)]);

        public Task LoginsRotatedAsync(string tenantId, long version, CancellationToken cancellationToken = default)
            => AddAsync(tenantId,
            [
                new NameValueEntry(TypeField, ChangeSignalTypes.LoginsRotated),
                new NameValueEntry(VersionField, version.ToString(CultureInfo.InvariantCulture)),
            ]);

        public Task SecretChangedAsync(string tenantId, string name, long version, CancellationToken cancellationToken = default)
            => AddAsync(tenantId,
            [
                new NameValueEntry(TypeField, ChangeSignalTypes.SecretChanged),
                new NameValueEntry("name", name),
                new NameValueEntry(VersionField, version.ToString(CultureInfo.InvariantCulture)),
            ]);

        private Task AddAsync(string tenantId, NameValueEntry[] fields)
            => _cache.CacheDatabase().StreamAddAsync(
                FunctionAppConstants.ChangeStream(tenantId), fields,
                maxLength: FunctionAppConstants.ChangeStreamMaxLength, useApproximateMaxLength: true);
    }
}
