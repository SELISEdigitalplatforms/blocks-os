using Microsoft.Extensions.Configuration;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp
{
    /// <summary>
    /// Where OS writes the tenants' keys (actions into <c>fn:{t}:in</c>, change signals into <c>fn:{t}:changes</c>): the
    /// tenant pods' own Redis, through <c>Functions:App:Redis:WriterConnectionString</c> (a login that may only add to
    /// those streams). There is no fallback to the Blocks Redis: without it a write fails with a clear error.
    /// </summary>
    public interface ITenantRedis
    {
        IDatabase Database();
    }

    /// <inheritdoc cref="ITenantRedis"/>
    public sealed class TenantRedis : ITenantRedis, IDisposable
    {
        public const string WriterConnectionKey = "Functions:App:Redis:WriterConnectionString";

        private readonly Lazy<ConnectionMultiplexer>? _writer;

        public TenantRedis(IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            var connection = configuration[WriterConnectionKey];
            _writer = string.IsNullOrWhiteSpace(connection)
                ? null
                : new Lazy<ConnectionMultiplexer>(() => ConnectionMultiplexer.Connect(connection), LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public IDatabase Database()
        {
            if (_writer is null)
                throw FunctionAppException.Unavailable($"The function app tenant Redis is not set up ({WriterConnectionKey} is empty).");
            return _writer.Value.GetDatabase();
        }

        public void Dispose()
        {
            if (_writer is { IsValueCreated: true })
                _writer.Value.Dispose();
        }
    }
}
