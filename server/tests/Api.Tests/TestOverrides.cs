using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>
/// Lets one test answer for a service of the real Api for a while (the Api is built once per run, see
/// <see cref="ApiFactory"/>). <see cref="Wrap{T}"/> (called by <see cref="ApiFactory"/>) puts a forwarding proxy in
/// place of the service's registration: it calls the real service unless a test has set an override with
/// <see cref="Use{T}"/>, until that test disposes it. The Api's tests run one at a time (one collection), so an override
/// cannot leak into another test while it is set.
/// </summary>
public static class TestOverrides
{
    private static readonly ConcurrentDictionary<Type, object> _overrides = new();

    /// <summary>Answers calls to <typeparamref name="T"/> with <paramref name="replacement"/> until disposed.</summary>
    public static IDisposable Use<T>(T replacement) where T : class
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (!_overrides.TryAdd(typeof(T), replacement))
        {
            throw new InvalidOperationException($"{typeof(T).Name} is already overridden.");
        }

        return new Restore(typeof(T));
    }

    internal static object? Current(Type type) => _overrides.TryGetValue(type, out var value) ? value : null;

    /// <summary>Replaces the (single) registration of <typeparamref name="T"/> with a forwarding proxy over it.</summary>
    public static void Wrap<T>(IServiceCollection services) where T : class
    {
        var descriptor = services.Last(d => d.ServiceType == typeof(T));
        var index = services.IndexOf(descriptor);
        services[index] = new ServiceDescriptor(typeof(T), sp =>
        {
            var inner = descriptor.ImplementationInstance as T
                ?? (descriptor.ImplementationFactory is { } factory
                    ? (T)factory(sp)
                    : (T)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!));
            var proxy = DispatchProxy.Create<T, ForwardingProxy<T>>();
            ((ForwardingProxy<T>)(object)proxy).Inner = inner;
            return proxy;
        }, descriptor.Lifetime);
    }

    private sealed class Restore(Type type) : IDisposable
    {
        public void Dispose() => _overrides.TryRemove(type, out _);
    }
}

/// <summary>Calls the override of <typeparamref name="T"/> when one is set, else the real service.</summary>
public class ForwardingProxy<T> : DispatchProxy where T : class
{
    internal T Inner { get; set; } = null!;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        var target = TestOverrides.Current(typeof(T)) ?? Inner;
        try
        {
            return targetMethod.Invoke(target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}

/// <summary>
/// The primary handler of the Api's outbound HTTP clients a test watches (the SES receiver's two clients): records
/// every request and answers from <see cref="Responder"/> (404 when none is set). Never reaches the network.
/// </summary>
public sealed class RecordingHandler : HttpMessageHandler
{
    public static RecordingHandler Instance { get; } = new();

    private readonly ConcurrentQueue<Uri> _requests = new();

    public Func<HttpRequestMessage, HttpResponseMessage>? Responder { get; set; }

    public IReadOnlyList<Uri> Requests => [.. _requests];

    public void Reset()
    {
        _requests.Clear();
        Responder = null;
    }

    /// <summary>Forgets the requests seen so far; the responder stays.</summary>
    public void ClearRequests() => _requests.Clear();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _requests.Enqueue(request.RequestUri!);
        return Task.FromResult(Responder?.Invoke(request) ?? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }
}
