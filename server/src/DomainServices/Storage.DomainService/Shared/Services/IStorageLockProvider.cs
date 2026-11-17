using System.Collections.Concurrent;

namespace Storage.DomainService.Services
{
    /// <summary>
    /// A named, non-blocking lock for storage work that must not run twice at once (for example finishing the same
    /// upload). Storage cannot reference <c>Blocks.Distributed</c> (the driver package stands alone), so it asks this
    /// interface; the default holds the lock inside the process, and the Api and workers register a Redis-backed
    /// implementation before calling <c>RegisterBlocksStorageServices</c> so the lock holds across replicas.
    /// </summary>
    public interface IStorageLockProvider
    {
        /// <summary>The held lock (dispose it to release), or null when another caller holds <paramref name="key"/>.</summary>
        IDisposable? TryAcquire(string key);
    }

    /// <summary>The default <see cref="IStorageLockProvider"/>: a lock per key inside this process.</summary>
    public sealed class InProcessStorageLockProvider : IStorageLockProvider
    {
        private readonly ConcurrentDictionary<string, byte> _held = new(StringComparer.Ordinal);

        public IDisposable? TryAcquire(string key)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            return _held.TryAdd(key, 0) ? new Releaser(_held, key) : null;
        }

        private sealed class Releaser : IDisposable
        {
            private readonly ConcurrentDictionary<string, byte> _held;
            private readonly string _key;
            private int _released;

            public Releaser(ConcurrentDictionary<string, byte> held, string key)
            {
                _held = held;
                _key = key;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _released, 1) == 0)
                    _held.TryRemove(_key, out _);
            }
        }
    }
}
