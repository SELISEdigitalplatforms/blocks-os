using System.Net.Sockets;
using StackExchange.Redis;

namespace Blocks.Distributed;

/// <summary>Exceptions that mean "Redis is unavailable or too slow right now", as opposed to a bug.</summary>
internal static class RedisFailure
{
    public static bool Is(Exception exception) =>
        exception is RedisException // connection, server and timeout errors (RedisTimeoutException is a TimeoutException too)
            or TimeoutException // our own WaitAsync bounds
            or ObjectDisposedException // the multiplexer was disposed (host shutting down)
            or SocketException
            or IOException;
}
