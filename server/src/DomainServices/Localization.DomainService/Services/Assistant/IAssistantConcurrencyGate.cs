namespace Localization.DomainService.Services
{
    /// <summary>
    /// Caps the Azure OpenAI calls in flight. <see cref="AssistantService"/> enters the gate around every call and
    /// disposes the returned slot when the call ends, whatever the outcome.
    /// The package default is <see cref="SemaphoreAssistantConcurrencyGate"/> (one process); a host that runs several
    /// replicas registers an adapter over a distributed semaphore before calling <c>AddLocalizationServices</c>.
    /// </summary>
    public interface IAssistantConcurrencyGate
    {
        /// <summary>Waits for a free slot. Dispose the result to give the slot back.</summary>
        ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>In-process gate: a <see cref="SemaphoreSlim"/> of 8 unless told otherwise.</summary>
    public sealed class SemaphoreAssistantConcurrencyGate : IAssistantConcurrencyGate, IDisposable
    {
        public const int DefaultCapacity = 8;

        private readonly SemaphoreSlim _semaphore;

        public SemaphoreAssistantConcurrencyGate(int capacity = DefaultCapacity)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
            Capacity = capacity;
            _semaphore = new SemaphoreSlim(capacity, capacity);
        }

        public int Capacity { get; }

        public async ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken = default)
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new Slot(_semaphore);
        }

        public void Dispose() => _semaphore.Dispose();

        private sealed class Slot(SemaphoreSlim semaphore) : IDisposable
        {
            private SemaphoreSlim? _semaphore = semaphore;

            public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
        }
    }
}
