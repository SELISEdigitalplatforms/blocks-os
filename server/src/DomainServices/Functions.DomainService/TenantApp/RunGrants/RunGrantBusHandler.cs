using System.Text.Json;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp.RunGrants
{
    /// <summary>
    /// Serves one run grant request of the stream: checks it, skips expired and repeated ones, runs the same
    /// <see cref="IRunGrantService"/> as the old route, pushes the reply and acknowledges the entry. It never logs a
    /// request together with its reply, and never a token.
    /// </summary>
    public sealed class RunGrantBusHandler(IRunGrantService runGrants, ILogger<RunGrantBusHandler> logger, TimeProvider? clock = null)
    {
        // KEYS: reply list. ARGV: reply json, ttl seconds. One step, so a reply never stays without an end.
        private const string ReplyScript = """
            redis.call('RPUSH', KEYS[1], ARGV[1])
            redis.call('EXPIRE', KEYS[1], ARGV[2])
            return 1
            """;

        /// <summary>The request time is the service clock's: a request is dropped only when it is this much past its end.</summary>
        private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(5);

        private readonly TimeProvider _clock = clock ?? TimeProvider.System;

        /// <summary>Serves the entry and acknowledges it, unless the reply could not be written (the entry then stays pending and is taken over later).</summary>
        public async Task HandleAsync(IDatabase database, StreamEntry entry, CancellationToken cancellationToken = default)
        {
            var request = Parse(entry);
            if (request is null)
            {
                await AckAsync(database, entry);
                return;
            }

            // At most once: a request id served (or being served) by any replica is never served again, so an attempt's
            // token is issued once even when the entry is delivered twice or taken over from a dead replica.
            var requestId = request.RequestId!;
            if (!await database.StringSetAsync(RunGrantBus.SeenKey(requestId), "1", RunGrantBus.SeenTtl, When.NotExists))
            {
                await AckAsync(database, entry);
                return;
            }

            var reply = await ServeAsync(request, cancellationToken);
            logger.LogInformation("Run grant request {RequestId} ({Op}) answered {Status}", requestId, request.Op, reply.Status);
            await database.ScriptEvaluateAsync(ReplyScript,
                [RunGrantBus.ReplyKey(requestId)], [JsonSerializer.Serialize(reply), (int)RunGrantBus.ReplyTtl.TotalSeconds]);
            await AckAsync(database, entry);
        }

        /// <summary>The request of an entry; null (the entry is dropped) when it is not valid or its time has passed.</summary>
        private RunGrantBusRequest? Parse(StreamEntry entry)
        {
            RunGrantBusRequest? request;
            try
            {
                request = JsonSerializer.Deserialize<RunGrantBusRequest>((string?)entry[RunGrantBus.RequestField] ?? string.Empty);
            }
            catch (JsonException)
            {
                request = null;
            }

            if (request is null || !Guid.TryParseExact(request.RequestId, "D", out _)
                || request.Op is not (RunGrantBus.TokenOp or RunGrantBus.ReleaseOp))
            {
                logger.LogWarning("Run grant stream entry {EntryId} is not a valid request; dropped", entry.Id);
                return null;
            }

            if (request.ExpiresAt is not { } expiresAt || expiresAt + ClockSkew <= _clock.GetUtcNow())
            {
                logger.LogInformation("Run grant request {RequestId} expired before it was served; dropped", request.RequestId);
                return null;
            }

            return request;
        }

        private async Task<RunGrantBusReply> ServeAsync(RunGrantBusRequest request, CancellationToken cancellationToken)
        {
            try
            {
                if (request.Op == RunGrantBus.ReleaseOp)
                {
                    await runGrants.ReleaseAsync(new RunGrantReleaseRequest(request.TenantId, request.RunId, request.FunctionId), cancellationToken);
                    return new RunGrantBusReply { Status = 200 };
                }

                var token = await runGrants.TokenAsync(new RunGrantTokenRequest(request.TenantId, request.RunId, request.FunctionId, request.Attempt), cancellationToken);
                return new RunGrantBusReply { Status = 200, Token = token.AccessToken };
            }
            catch (FunctionAppException ex)
            {
                return new RunGrantBusReply { Status = StatusOf(ex) };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Run grant request {RequestId} failed", request.RequestId);
                return new RunGrantBusReply { Status = 500 };
            }
        }

        /// <summary>The statuses of the contract: 404, 409 and 503 as the old route answered them; anything else is a 500.</summary>
        private static int StatusOf(FunctionAppException ex) => ex.StatusCode is 404 or 409 or 503 ? ex.StatusCode : 500;

        private static Task AckAsync(IDatabase database, StreamEntry entry)
            => database.StreamAcknowledgeAsync(RunGrantBus.RequestStream, RunGrantBus.Group, entry.Id);
    }
}
