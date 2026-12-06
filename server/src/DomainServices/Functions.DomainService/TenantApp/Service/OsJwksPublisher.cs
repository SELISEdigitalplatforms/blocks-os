using System.Text.Json;
using Blocks.Genesis;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>
    /// Keeps OS's public JWKS (<c>fnsys:os-jwks</c>, public keys only) in the Blocks Redis, where the blocks-functions
    /// service reads it to check the tokens OS signs. Written at start, then checked every 10 minutes and written again
    /// when it is missing or different (a key change, or a Redis that lost its data). Without a signing key nothing is
    /// written. A failed write is retried; it never stops the host.
    /// </summary>
    public sealed class OsJwksPublisher(IOsServiceTokenIssuer tokens, ICacheClient cache, IOptions<FunctionAppOptions> options, ILogger<OsJwksPublisher> logger) : BackgroundService
    {
        public const string Key = "fnsys:os-jwks";
        private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(15);
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (string.IsNullOrWhiteSpace(options.Value.Service.SigningKeyPem))
            {
                logger.LogWarning("The function app signing key is not configured; the OS JWKS is not published");
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = CheckEvery;
                try
                {
                    await PublishAsync();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    wait = RetryAfter;
                    logger.LogWarning(ex, "The OS JWKS could not be written to Redis; retrying");
                }

                try
                {
                    await Task.Delay(wait, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        /// <summary>Writes the key set when the stored one differs; returns whether it wrote.</summary>
        internal async Task<bool> PublishAsync()
        {
            var json = JsonSerializer.Serialize(tokens.Jwks(), Json);
            var database = cache.CacheDatabase();
            if ((string?)await database.StringGetAsync(Key) == json) return false;
            await database.StringSetAsync(Key, json);
            logger.LogInformation("The OS JWKS was written to Redis");
            return true;
        }
    }
}
