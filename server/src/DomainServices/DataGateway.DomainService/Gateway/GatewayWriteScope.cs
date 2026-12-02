using MongoDB.Driver;

namespace DataGateway.DomainService.Gateway;

/// <summary>
/// The ambient state of one REST batch (spec §6.5), read by the singleton <c>GqlDbRepository</c> and the engine, so
/// neither needs a new parameter and every <c>IGqlDbRepository</c> double keeps compiling:
/// <list type="bullet">
/// <item><see cref="Database"/>: the data source resolved once at the start of the batch; every repository call made
/// inside the scope uses it instead of resolving the tenant's route again (C15, H9). System-entity reads in the tenant's
/// default database are not affected (rule 3).</item>
/// <item><see cref="Session"/>: set only while a transaction attempt runs; every repository call on the pinned database
/// then passes it, reads included.</item>
/// <item>The deferred after-write list: in a transaction the engine's after-write work (events, notifications) is held
/// here and enqueued only after a confirmed commit.</item>
/// </list>
/// No scope means exactly today's behaviour: the repository resolves the route per call and passes no session.
/// </summary>
internal sealed class GatewayWriteScope : IDisposable
{
    private static readonly AsyncLocal<GatewayWriteScope?> Ambient = new();

    private readonly List<Func<Task>> _deferred = [];

    /// <summary>
    /// One session call at a time: a driver session is not safe for concurrent use, and a lookup could fan out.
    /// Only taken while <see cref="Session"/> is set.
    /// </summary>
    private readonly SemaphoreSlim _sessionGate = new(1, 1);

    internal GatewayWriteScope(IMongoDatabase database)
    {
        Database = database ?? throw new ArgumentNullException(nameof(database));
    }

    /// <summary>The scope of the current async flow, or null outside a batch.</summary>
    internal static GatewayWriteScope? Current => Ambient.Value;

    internal IMongoDatabase Database { get; }

    internal IClientSessionHandle? Session { get; private set; }

    /// <summary>True while a transaction attempt runs on this scope.</summary>
    internal bool InTransaction => Session is not null;

    /// <summary>Makes <paramref name="scope"/> the current one until the returned handle is disposed.</summary>
    internal static IDisposable Enter(GatewayWriteScope scope)
    {
        var previous = Ambient.Value;
        Ambient.Value = scope;
        return new Restore(previous);
    }

    /// <summary>Starts a transaction attempt: the session is passed from now on and the deferred list starts empty.</summary>
    internal void BeginTransaction(IClientSessionHandle session)
    {
        if (Session is not null)
            throw new InvalidOperationException("A transaction is already running in this batch.");
        Session = session;
        _deferred.Clear();
    }

    /// <summary>Ends the attempt and returns its deferred work, in the order it was added.</summary>
    internal IReadOnlyList<Func<Task>> EndTransaction()
    {
        Session = null;
        var deferred = _deferred.ToList();
        _deferred.Clear();
        return deferred;
    }

    /// <summary>Holds after-write work until the transaction commits.</summary>
    internal void Defer(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Session is null)
            throw new InvalidOperationException("After-write work is deferred only inside a transaction.");
        _deferred.Add(work);
    }

    /// <summary>
    /// Serialises the calls that use the current scope's session; a no-op handle outside a transaction, so a call made
    /// without a scope behaves as before.
    /// </summary>
    internal static Task<IDisposable> SessionGateAsync(CancellationToken cancellationToken = default) =>
        Current is { Session: not null } scope ? scope.TakeGateAsync(cancellationToken) : Task.FromResult<IDisposable>(NoGate.Instance);

    /// <summary>As <see cref="SessionGateAsync(CancellationToken)"/> for a call that may run without the session.</summary>
    internal static Task<IDisposable> SessionGateAsync(IClientSessionHandle? session, CancellationToken cancellationToken) =>
        session is null ? Task.FromResult<IDisposable>(NoGate.Instance) : SessionGateAsync(cancellationToken);

    private async Task<IDisposable> TakeGateAsync(CancellationToken cancellationToken)
    {
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Gate(_sessionGate);
    }

    public void Dispose() => _sessionGate.Dispose();

    private sealed class Restore(GatewayWriteScope? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }

    private sealed class Gate(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                semaphore.Release();
        }
    }

    private sealed class NoGate : IDisposable
    {
        internal static readonly NoGate Instance = new();

        public void Dispose()
        {
            // Nothing was taken.
        }
    }
}

/// <summary>
/// Resolves the tenant's data source the way every repository call does (Default → the Blocks database, Custom → the
/// data-source client cache), once, for <see cref="GatewayWriteScope"/>. Implemented by <c>GqlDbRepository</c>.
/// </summary>
internal interface IGatewayDatabaseResolver
{
    Task<IMongoDatabase> ResolveDatabaseAsync();
}
