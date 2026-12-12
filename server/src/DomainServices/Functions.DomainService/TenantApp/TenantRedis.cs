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
        /// <summary>The writer's database. Throws <see cref="FunctionAppException"/> (503) when it is not set up or its setting is not valid.</summary>
        IDatabase Database();
    }

    /// <inheritdoc cref="ITenantRedis"/>
    /// <remarks>
    /// The client connects once and then reconnects by itself (<c>abortConnect=false</c>): a Redis that cannot be reached
    /// for a moment fails only the commands of that moment (<see cref="RedisConnectionException"/>), never every later
    /// call of the process (a <see cref="Lazy{T}"/> keeps the first connect failure for good).
    /// </remarks>
    public sealed class TenantRedis : ITenantRedis, IDisposable
    {
        public const string WriterConnectionKey = "Functions:App:Redis:WriterConnectionString";

        private readonly string? _connection;
        private readonly Lock _gate = new();
        private ConnectionMultiplexer? _writer;

        public TenantRedis(IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            var connection = configuration[WriterConnectionKey];
            _connection = string.IsNullOrWhiteSpace(connection) ? null : connection;
        }

        public IDatabase Database()
        {
            if (_connection is null)
                throw FunctionAppException.Unavailable($"The function app tenant Redis is not set up ({WriterConnectionKey} is empty).");
            var writer = Volatile.Read(ref _writer);
            if (writer is not null) return writer.GetDatabase();
            lock (_gate)
            {
                _writer ??= Connect(_connection);
                return _writer.GetDatabase();
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _writer?.Dispose();
                _writer = null;
            }
        }

        private static ConnectionMultiplexer Connect(string connection)
        {
            ConfigurationOptions options;
            try
            {
                options = ConfigurationOptions.Parse(connection);
            }
            catch (ArgumentException)
            {
                // Only the setting's name: the message could quote the connection text.
                throw FunctionAppException.Unavailable($"The function app tenant Redis setting ({WriterConnectionKey}) is not valid.");
            }
            options.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(options);
        }
    }
}
