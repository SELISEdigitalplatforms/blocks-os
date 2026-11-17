using Blocks.Distributed;
using Localization.DomainService.Services;

namespace Api.Composition.Localization;

/// <summary>
/// <see cref="IAssistantConcurrencyGate"/> over <see cref="IDistributedSemaphore"/>: the cap on Azure OpenAI calls
/// (<see cref="Name"/>, <see cref="Capacity"/> permits) is shared by every replica of the Api and of
/// Localization.Worker (design §8), where the in-package default holds it inside one process.
/// <para>
/// This file is compiled into the Api and into Localization.Worker (one source, so the two hosts cannot drift); the
/// driver package has no dependency on <c>Blocks.Distributed</c>.
/// </para>
/// <para>
/// <see cref="IDistributedSemaphore.TryEnterAsync"/> answers <see langword="null"/> when no permit became free in time or
/// Redis is unavailable. The gate keeps waiting, as the in-process semaphore does, until a permit is free or the caller
/// cancels; a short pause between attempts keeps an unreachable Redis from becoming a hot loop.
/// </para>
/// </summary>
public sealed class DistributedAssistantConcurrencyGate(IDistributedSemaphore semaphore) : IAssistantConcurrencyGate
{
    public const string Name = "localization:azure-openai";
    public const int Capacity = 8;

    private static readonly TimeSpan _attemptTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _retryPause = TimeSpan.FromMilliseconds(250);

    public async ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            var permit = await semaphore.TryEnterAsync(Name, Capacity, _attemptTimeout, cancellationToken).ConfigureAwait(false);
            if (permit is not null)
            {
                return new Slot(permit);
            }

            await Task.Delay(_retryPause, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class Slot(IAsyncDisposable permit) : IDisposable
    {
        private IAsyncDisposable? _permit = permit;

        // Giving the permit back is a Redis call; fire it off the call's path, the permit also expires on its own.
        public void Dispose()
        {
            var permit = Interlocked.Exchange(ref _permit, null);
            if (permit is not null)
            {
                _ = permit.DisposeAsync().AsTask().ContinueWith(static _ => { }, TaskScheduler.Default);
            }
        }
    }
}
