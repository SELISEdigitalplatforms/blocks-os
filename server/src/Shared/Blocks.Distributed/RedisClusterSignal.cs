using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using Blocks.Genesis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Blocks.Distributed;

/// <summary>
/// <see cref="IClusterSignal"/> on Redis pub/sub, channel <c>{KeyPrefix}signal:{channel}</c>, through the subscriber of
/// the Genesis multiplexer (<c>ICacheClient.CacheDatabase().Multiplexer.GetSubscriber()</c>). Genesis'
/// own <c>SubscribeAsync</c>/<c>UnsubscribeAsync</c> are not used because they keep one handler per channel and
/// unsubscribe the whole channel.
/// <para>
/// Each subscription registers its own handler delegate (so disposing one leaves the others on the same channel),
/// queues payloads in an in-process channel and calls the caller's handler from a single loop: one at a time, in
/// arrival order. Registration is retried in the background until Redis accepts it; StackExchange.Redis re-subscribes
/// after a reconnect.
/// </para>
/// </summary>
public sealed partial class RedisClusterSignal : IClusterSignal
{
    private static readonly TimeSpan _maxRetryDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _unsubscribeWait = TimeSpan.FromSeconds(5);

    private readonly ICacheClient _cache;
    private readonly DistributedOptions _options;
    private readonly ILogger<RedisClusterSignal> _logger;

    public RedisClusterSignal(ICacheClient cache, IOptions<DistributedOptions> options, ILogger<RedisClusterSignal> logger)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _cache = cache;
        _options = options.Value;
        _logger = logger;
    }

    private ISubscriber Subscriber => _cache.CacheDatabase().Multiplexer.GetSubscriber();

    public async Task PublishAsync(string channel, string payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(payload);
        await Subscriber.PublishAsync(RedisChannel.Literal(_options.SignalChannel(channel)), payload).ConfigureAwait(false);
    }

    public IDisposable Subscribe(string channel, Func<string, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(handler);
        return new Subscription(this, RedisChannel.Literal(_options.SignalChannel(channel)), handler);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not subscribe to {Channel}; retrying")]
    private static partial void LogSubscribeFailed(ILogger logger, Exception exception, string channel);

    [LoggerMessage(Level = LogLevel.Error, Message = "Signal handler for {Channel} failed")]
    private static partial void LogHandlerFailed(ILogger logger, Exception exception, string channel);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not unsubscribe from {Channel}")]
    private static partial void LogUnsubscribeFailed(ILogger logger, Exception exception, string channel);

    private sealed class Subscription : IDisposable
    {
        private readonly RedisClusterSignal _owner;
        private readonly RedisChannel _channel;
        private readonly Func<string, Task> _handler;
        private readonly Channel<string> _inbox = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Action<RedisChannel, RedisValue> _onMessage;

        public Subscription(RedisClusterSignal owner, RedisChannel channel, Func<string, Task> handler)
        {
            _owner = owner;
            _channel = channel;
            _handler = handler;
            _onMessage = (_, value) => _inbox.Writer.TryWrite(value.ToString());
            _ = Task.Run(SubscribeAsync);
            _ = Task.Run(DispatchAsync);
        }

        private bool IsDisposed => _stopped.Task.IsCompleted;

        private async Task SubscribeAsync()
        {
            var delay = TimeSpan.FromMilliseconds(250);
            while (!IsDisposed)
            {
                try
                {
                    await _owner.Subscriber.SubscribeAsync(_channel, _onMessage).ConfigureAwait(false);
                    if (IsDisposed)
                    {
                        await RemoveHandlerAsync().ConfigureAwait(false); // disposed while subscribing
                    }

                    return;
                }
                catch (Exception ex) when (RedisFailure.Is(ex))
                {
                    // The handler may be registered locally even though the server call failed: remove it so the
                    // retry does not register it twice.
                    await RemoveHandlerAsync().ConfigureAwait(false);
                    LogSubscribeFailed(_owner._logger, ex, _channel.ToString());
                }

                await Task.WhenAny(Task.Delay(delay), _stopped.Task).ConfigureAwait(false);
                delay = delay * 2 < _maxRetryDelay ? delay * 2 : _maxRetryDelay;
            }
        }

        [SuppressMessage("Design", "CA1031", Justification = "A failing handler must not end the subscription; it is logged.")]
        private async Task DispatchAsync()
        {
            await foreach (var payload in _inbox.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (IsDisposed)
                {
                    return;
                }

                try
                {
                    await _handler(payload).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LogHandlerFailed(_owner._logger, ex, _channel.ToString());
                }
            }
        }

        private async Task RemoveHandlerAsync()
        {
            try
            {
                // Removes only this delegate (at once, locally); the server-side UNSUBSCRIBE is sent only when no
                // handler is left on the channel.
                await RedisCall.BoundedAsync(
                    async () => { await _owner.Subscriber.UnsubscribeAsync(_channel, _onMessage).ConfigureAwait(false); return true; },
                    _unsubscribeWait).ConfigureAwait(false);
            }
            catch (Exception ex) when (RedisFailure.Is(ex))
            {
                LogUnsubscribeFailed(_owner._logger, ex, _channel.ToString());
            }
        }

        public void Dispose()
        {
            if (!_stopped.TrySetResult())
            {
                return;
            }

            _inbox.Writer.TryComplete();
            RedisCall.InBackground(RemoveHandlerAsync);
        }
    }
}
