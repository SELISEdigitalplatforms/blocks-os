using System.Reflection;

namespace Workers.Tests.LogicHost;

/// <summary>
/// Holds every delivery that reaches a gated call until <see cref="Expected"/> deliveries are there, or
/// <see cref="Wait"/> has passed, then lets them all through at once. Put in front of the "was this event already
/// started?" read, it makes the race a dedupe must win certain instead of a matter of timing: without the Redis lock,
/// all three deliveries read "not started" together and each starts its own run; with it, only the lock holder ever
/// gets to the read, and it goes on alone after <see cref="Wait"/>.
/// </summary>
internal sealed class RaceGate(int expected, TimeSpan wait)
{
    private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrived;

    public int Expected { get; } = expected;

    public TimeSpan Wait { get; } = wait;

    /// <summary>How many deliveries reached a gated call (per gate).</summary>
    public int Arrived => Volatile.Read(ref _arrived);

    public async Task PassAsync()
    {
        if (Interlocked.Increment(ref _arrived) >= Expected)
        {
            _all.TrySetResult();
        }

        await Task.WhenAny(_all.Task, Task.Delay(Wait));
    }

    /// <summary>
    /// <paramref name="inner"/> behind a proxy whose <paramref name="method"/> (an async method) passes this gate first.
    /// </summary>
    public T Before<T>(T inner, string method) where T : class
    {
        var proxy = DispatchProxy.Create<T, GatedProxy<T>>();
        var gated = (GatedProxy<T>)(object)proxy;
        gated.Inner = inner;
        gated.Method = method;
        gated.Gate = this;
        return proxy;
    }
}

#pragma warning disable CA1812 // Created by DispatchProxy.
internal class GatedProxy<T> : DispatchProxy where T : class
#pragma warning restore CA1812
{
    private static readonly MethodInfo Wrap = typeof(GatedProxy<T>).GetMethod(nameof(WrapAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    internal T Inner { get; set; } = null!;

    internal string Method { get; set; } = string.Empty;

    internal RaceGate Gate { get; set; } = null!;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name != Method)
        {
            return Call(targetMethod, args);
        }

        var result = targetMethod.ReturnType.GetGenericArguments().Single();
        return Wrap.MakeGenericMethod(result).Invoke(null, [Gate, (Func<object?>)(() => Call(targetMethod, args))]);
    }

    private object? Call(MethodInfo method, object?[]? args)
    {
        try
        {
            return method.Invoke(Inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }

    private static async Task<TResult> WrapAsync<TResult>(RaceGate gate, Func<object?> call)
    {
        await gate.PassAsync();
        return await (Task<TResult>)call()!;
    }
}
