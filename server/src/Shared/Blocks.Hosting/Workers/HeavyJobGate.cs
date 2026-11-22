using Blocks.Genesis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blocks.Hosting.Workers;

/// <summary>
/// Caps how many jobs of one kind run at once in this process. Genesis applies one prefetch/concurrency setting to
/// every queue; in the merged worker a heavy job (import, export, translate-all, migration) must not start several
/// at a time. One instance per job kind, registered keyed by the kind; limit from <c>Worker:HeavyJobs:&lt;Kind&gt;:Max</c>.
/// </summary>
public sealed class HeavyJobGate(int max)
{
    public const int DefaultMax = 2;

    private readonly SemaphoreSlim _semaphore = new(max > 0 ? max : throw new ArgumentOutOfRangeException(nameof(max)), max);

    public int Max { get; } = max;

    public static string ConfigKey(string kind) => $"Worker:HeavyJobs:{kind}:Max";

    /// <summary>Waits for a free slot, runs <paramref name="job"/>, and always frees the slot.</summary>
    public async Task RunAsync(Func<Task> job)
    {
        await _semaphore.WaitAsync();
        try
        {
            await job();
        }
        finally
        {
            _semaphore.Release();
        }
    }
}

/// <summary>Runs the inner consumer inside the gate of its job kind.</summary>
public sealed class GatedConsumer<TEvent>(IConsumer<TEvent> inner, HeavyJobGate gate) : IConsumer<TEvent>
    where TEvent : class
{
    public Task Consume(TEvent context) => gate.RunAsync(() => inner.Consume(context));
}

public static class HeavyJobGateRegistration
{
    /// <summary>
    /// Registers <typeparamref name="TConsumer"/> as the consumer of <typeparamref name="TEvent"/>, wrapped in the gate
    /// for <paramref name="kind"/> (created once per kind; max from <c>Worker:HeavyJobs:&lt;kind&gt;:Max</c>, default 2).
    /// </summary>
    public static IServiceCollection AddGatedConsumer<TEvent, TConsumer>(this IServiceCollection services, string kind)
        where TEvent : class
        where TConsumer : class, IConsumer<TEvent>
    {
        services.TryAddKeyedSingleton(kind, (sp, _) =>
            new HeavyJobGate(sp.GetRequiredService<IConfiguration>().GetValue(HeavyJobGate.ConfigKey(kind), HeavyJobGate.DefaultMax)));
        services.AddSingleton<TConsumer>();
        services.AddSingleton<IConsumer<TEvent>>(sp =>
            new GatedConsumer<TEvent>(sp.GetRequiredService<TConsumer>(), sp.GetRequiredKeyedService<HeavyJobGate>(kind)));
        return services;
    }
}
