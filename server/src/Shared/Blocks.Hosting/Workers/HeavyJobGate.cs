using Blocks.Genesis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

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

/// <summary>The job kind a heavy consumer type belongs to (selects its keyed <see cref="HeavyJobGate"/>).</summary>
public sealed record HeavyJobKind<TConsumer>(string Kind);

/// <summary>
/// Runs the inner consumer inside the gate of its job kind. A closed generic type (not a factory) so Genesis's
/// RoutingTable, which reads <c>ServiceDescriptor.ImplementationType</c>, still finds the route.
/// </summary>
public sealed class GatedConsumer<TEvent, TConsumer>(TConsumer inner, HeavyJobKind<TConsumer> kind, IServiceProvider services) : IConsumer<TEvent>
    where TEvent : class
    where TConsumer : class, IConsumer<TEvent>
{
    private readonly HeavyJobGate _gate = services.GetRequiredKeyedService<HeavyJobGate>(kind.Kind);

    public Task Consume(TEvent context) => _gate.RunAsync(() => inner.Consume(context));
}

/// <summary>A job kind <see cref="HeavyJobGateRegistration.AddGatedConsumer{TEvent, TConsumer}"/> registered a gate for.</summary>
public sealed record HeavyJobGateKind(string Kind);

/// <summary>
/// Creates every registered <see cref="HeavyJobGate"/> when the host starts, so a bad
/// <c>Worker:HeavyJobs:&lt;Kind&gt;:Max</c> stops the host naming the setting. Gates are created lazily otherwise: the
/// first heavy message would fail instead, and Genesis's dispatcher logs and drops a message whose consumer throws.
/// Registered by the parts, so it starts before Genesis's message workers (added after the parts).
/// </summary>
public sealed class HeavyJobGateCheck(IEnumerable<HeavyJobGateKind> kinds, IServiceProvider services, IConfiguration configuration) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var kind in kinds.Select(k => k.Kind).Distinct(StringComparer.Ordinal))
        {
            try
            {
                services.GetRequiredKeyedService<HeavyJobGate>(kind);
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
            {
                var key = HeavyJobGate.ConfigKey(kind);
                throw new InvalidOperationException($"{key} is '{configuration[key]}': it must be a whole number of 1 or more.", ex);
            }
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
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
        services.AddSingleton(new HeavyJobGateKind(kind));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, HeavyJobGateCheck>());
        // Factory, not ImplementationType: RoutingTable would otherwise see TConsumer as a second consumer of TEvent.
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<TConsumer>(sp));
        services.AddSingleton(new HeavyJobKind<TConsumer>(kind));
        services.AddSingleton<IConsumer<TEvent>, GatedConsumer<TEvent, TConsumer>>();
        return services;
    }
}
