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
internal sealed class GatewayWriteScope
{
    private static readonly AsyncLocal<GatewayWriteScope?> Ambient = new();

    private readonly List<Func<Task>> _deferred = [];

    /// <summary>
    /// One session call at a time: a driver session is not safe for concurrent use, and a lookup could fan out.
    /// Only taken while <see cref="Session"/> is set. Never disposed: it holds no wait handle (nothing to release), and
    /// work still running after the batch must not meet a disposed gate.
    /// </summary>
    private readonly SemaphoreSlim _sessionGate = new(1, 1);

    private int _succeededSessionCalls;

    internal GatewayWriteScope(IMongoDatabase database)
    {
        Database = database ?? throw new ArgumentNullException(nameof(database));
    }

    /// <summary>The scope of the current async flow, or null outside a batch.</summary>
    internal static GatewayWriteScope? Current => Ambient.Value;

    internal IMongoDatabase Database { get; }

    internal IClientSessionHandle? Session { get; private set; }

    /// <summary>
    /// The session calls of the current attempt that succeeded (each repository call on the session reports it through
    /// its <see cref="SessionCall"/>), so a refusal can be told to come from the attempt's first transaction command.
    /// </summary>
    internal int SucceededSessionCalls => Volatile.Read(ref _succeededSessionCalls);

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
        Volatile.Write(ref _succeededSessionCalls, 0);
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
    internal static Task<SessionCall> SessionGateAsync(CancellationToken cancellationToken = default) =>
        Current is { Session: not null } scope ? scope.TakeGateAsync(cancellationToken) : Task.FromResult(SessionCall.None);

    /// <summary>As <see cref="SessionGateAsync(CancellationToken)"/> for a call that may run without the session.</summary>
    internal static Task<SessionCall> SessionGateAsync(IClientSessionHandle? session, CancellationToken cancellationToken) =>
        session is null ? Task.FromResult(SessionCall.None) : SessionGateAsync(cancellationToken);

    private async Task<SessionCall> TakeGateAsync(CancellationToken cancellationToken)
    {
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new SessionCall(this);
    }

    /// <summary>
    /// One repository call holding the session gate: <see cref="Succeeded"/> after its command returned, then disposed
    /// (which releases the gate). <see cref="None"/> outside a transaction does nothing.
    /// </summary>
    internal sealed class SessionCall : IDisposable
    {
        internal static readonly SessionCall None = new(null);

        private readonly GatewayWriteScope? _scope;
        private int _released;

        internal SessionCall(GatewayWriteScope? scope) => _scope = scope;

        public void Succeeded()
        {
            if (_scope is not null)
                Interlocked.Increment(ref _scope._succeededSessionCalls);
        }

        public void Dispose()
        {
            if (_scope is not null && Interlocked.Exchange(ref _released, 1) == 0)
                _scope._sessionGate.Release();
        }
    }

    private sealed class Restore(GatewayWriteScope? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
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
