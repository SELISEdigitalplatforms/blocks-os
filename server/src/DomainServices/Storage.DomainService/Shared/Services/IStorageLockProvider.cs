using System.Collections.Concurrent;

namespace Storage.DomainService.Services
{
    /// <summary>
    /// A named, non-blocking lock lease for storage work that must not run twice at once (for example finishing the
    /// same upload). Storage cannot reference <c>Blocks.Distributed</c> (the driver package stands alone), so it asks
    /// this interface; the default holds the lease inside the process, and the Api and workers register a
    /// Redis-backed implementation before calling <c>RegisterBlocksStorageServices</c> so it holds across replicas.
    /// </summary>
    public interface IStorageLockProvider
    {
        /// <summary>
        /// Takes the lease on <paramref name="key"/> for at most <paramref name="ttl"/> (a crashed holder cannot block
        /// the key for longer). Returns the held lease (dispose it to release), or null when another caller holds it.
        /// </summary>
        ValueTask<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default);
    }

    /// <summary>The default <see cref="IStorageLockProvider"/>: a lease per key inside this process.</summary>
    public sealed class InProcessStorageLockProvider : IStorageLockProvider
    {
        private readonly ConcurrentDictionary<string, Lease> _held = new(StringComparer.Ordinal);
        private readonly TimeProvider _time;

        public InProcessStorageLockProvider() : this(TimeProvider.System)
        {
        }

        internal InProcessStorageLockProvider(TimeProvider time) => _time = time;

        public ValueTask<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
            ct.ThrowIfCancellationRequested();

            var now = _time.GetUtcNow();
            var lease = new Lease(this, key, now + ttl);
            while (true)
            {
                if (_held.TryAdd(key, lease))
                    return new ValueTask<IAsyncDisposable?>(lease);

                if (_held.TryGetValue(key, out var current))
                {
                    if (current.ExpiresAt > now)
                        return new ValueTask<IAsyncDisposable?>((IAsyncDisposable?)null);

                    // The holder's lease ran out: take the key over (only if it is still that same lease).
                    if (_held.TryUpdate(key, lease, current))
                        return new ValueTask<IAsyncDisposable?>(lease);
                }
            }
        }

        private sealed class Lease : IAsyncDisposable
        {
            private readonly InProcessStorageLockProvider _owner;
            private readonly string _key;
            private int _released;

            public Lease(InProcessStorageLockProvider owner, string key, DateTimeOffset expiresAt)
            {
                _owner = owner;
                _key = key;
                ExpiresAt = expiresAt;
            }

            public DateTimeOffset ExpiresAt { get; }

            public ValueTask DisposeAsync()
            {
                if (Interlocked.Exchange(ref _released, 1) == 0)
                {
                    // Remove only this lease: an expired one must not release its successor.
                    ((ICollection<KeyValuePair<string, Lease>>)_owner._held).Remove(new KeyValuePair<string, Lease>(_key, this));
                }

                return ValueTask.CompletedTask;
            }
        }
    }
}
