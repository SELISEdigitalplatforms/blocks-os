using Blocks.Genesis;
using Microsoft.Extensions.Configuration;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp
{
    /// <summary>
    /// Where OS writes the tenants' keys (actions into <c>fn:{t}:in</c>, change signals into <c>fn:{t}:changes</c>).
    /// With the Redis door the tenant pods live on a Redis of their own: OS writes there through
    /// <c>Functions:App:Redis:WriterConnectionString</c> (a login that may only add to those streams). Without it,
    /// the Blocks Redis as before.
    /// </summary>
    public interface ITenantRedis
    {
        IDatabase Database();
    }

    /// <inheritdoc cref="ITenantRedis"/>
    public sealed class TenantRedis : ITenantRedis, IDisposable
    {
        public const string WriterConnectionKey = "Functions:App:Redis:WriterConnectionString";

        private readonly ICacheClient _cache;
        private readonly Lazy<ConnectionMultiplexer>? _writer;

        public TenantRedis(ICacheClient cache, IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            _cache = cache;
            var connection = configuration[WriterConnectionKey];
            _writer = string.IsNullOrWhiteSpace(connection)
                ? null
                : new Lazy<ConnectionMultiplexer>(() => ConnectionMultiplexer.Connect(connection), LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public IDatabase Database() => _writer is null ? _cache.CacheDatabase() : _writer.Value.GetDatabase();

        public void Dispose()
        {
            if (_writer is { IsValueCreated: true })
                _writer.Value.Dispose();
        }
    }
}
