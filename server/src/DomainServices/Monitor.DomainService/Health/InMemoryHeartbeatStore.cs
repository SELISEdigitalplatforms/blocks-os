using System.Collections.Concurrent;

namespace Monitor.DomainService.Health
{
    /// <summary>Single-process default. Registered when nothing else is, e.g. inside the bundled driver.</summary>
    public sealed class InMemoryHeartbeatStore : IHeartbeatStore
    {
        private readonly ConcurrentDictionary<string, DateTimeOffset> _pings = new();

        public Task RecordPingAsync(string itemId, DateTimeOffset at)
        {
            _pings.AddOrUpdate(itemId, at, (_, current) => at > current ? at : current);
            return Task.CompletedTask;
        }

        public Task<DateTimeOffset?> GetLastPingAsync(string itemId) =>
            Task.FromResult<DateTimeOffset?>(_pings.TryGetValue(itemId, out var at) ? at : null);
    }
}
