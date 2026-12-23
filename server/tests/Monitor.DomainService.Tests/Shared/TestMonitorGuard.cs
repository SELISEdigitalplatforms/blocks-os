using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Monitor.DomainService.Shared.Utilities;

namespace Monitor.DomainService.Tests.Shared
{
    /// <summary>A real <see cref="MonitorOutboundGuard"/> with a fixed DNS answer, so no test needs a network.</summary>
    internal static class TestMonitorGuard
    {
        public static MonitorOutboundGuard ResolvingTo(params string[] addresses) =>
            new((_, _) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray()), MonitorOutboundGuard.IsBlockedAddress);

        public static MonitorOutboundGuard UnknownHost() =>
            new((_, _) => Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound)),
                MonitorOutboundGuard.IsBlockedAddress);
    }
}
