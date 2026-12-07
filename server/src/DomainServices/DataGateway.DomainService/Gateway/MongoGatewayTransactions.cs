using System.Diagnostics;
using DataGateway.DomainService.DataSources;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace DataGateway.DomainService.Gateway;

/// <summary>
/// <see cref="IGatewayTransactions"/> on MongoDB (spec §6.5). The data source is pinned in a
/// <see cref="GatewayWriteScope"/>, which the singleton repository and engine read; a transaction attempt is one
/// session with <c>snapshot</c> reads, <c>majority</c> writes and the primary.
/// <para>
/// Failures are classified by server code and error label, never by message: <c>TransientTransactionError</c> (and
/// <c>WriteConflict</c>, 112) retries the whole attempt; <c>UnknownTransactionCommitResult</c> retries the commit only;
/// <c>NoSuchTransaction</c> (251) and <c>TransactionExceededLifetimeLimitSeconds</c> (290) are a timeout;
/// <c>TransactionTooLarge</c> (257) and <c>TransactionTooLargeForCache</c> (388, also matched by name) too large; <c>IllegalOperation</c> (20) on a
/// transaction command, or the driver refusing to start one (a standalone server), not supported.
/// </para>
/// </summary>
public sealed class MongoGatewayTransactions : IGatewayTransactions
{
    /// <summary>The first attempt plus 3 retries.</summary>
    internal const int MaxAttempts = 4;

    /// <summary>The first commit plus 3 commit retries.</summary>
    internal const int MaxCommitCalls = 4;

    internal const string TransientTransactionErrorLabel = "TransientTransactionError";
    internal const string UnknownTransactionCommitResultLabel = "UnknownTransactionCommitResult";

    private const int IllegalOperationCode = 20;
    private const int WriteConflictCode = 112;
    private const int NoSuchTransactionCode = 251;
    private const int TransactionTooLargeCode = 257;
    private const int TransactionExceededLifetimeLimitSecondsCode = 290;
    private const int TransactionTooLargeForCacheCode = 388;
    private const string TransactionTooLargeForCacheCodeName = "TransactionTooLargeForCache";

    private static readonly TransactionOptions AttemptOptions = new(
        readConcern: ReadConcern.Snapshot,
        readPreference: ReadPreference.Primary,
        writeConcern: WriteConcern.WMajority);

    private readonly IGqlDbRepository _repository;
    private readonly IDataSourceTopologyProbe _topology;
    private readonly IAfterWriteQueue? _afterWrite;
    private readonly ILogger _logger;
    private readonly IGatewayTransactionSessionFactory _sessions;
    private readonly Func<int, Task> _backOff;

    public MongoGatewayTransactions(
        IGqlDbRepository repository,
        IDataSourceTopologyProbe topology,
        IAfterWriteQueue afterWrite,
        ILogger<MongoGatewayTransactions> logger)
        : this(repository, topology, afterWrite, logger, sessions: null, backOff: null)
    {
    }

    /// <summary>Test seam: an optional queue, the session factory (fault injection) and the back-off.</summary>
    internal MongoGatewayTransactions(
        IGqlDbRepository repository,
        IDataSourceTopologyProbe topology,
        IAfterWriteQueue? afterWrite,
        ILogger logger,
        IGatewayTransactionSessionFactory? sessions,
        Func<int, Task>? backOff)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _topology = topology ?? throw new ArgumentNullException(nameof(topology));
        _afterWrite = afterWrite;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _sessions = sessions ?? DriverTransactionSessionFactory.Instance;
        _backOff = backOff ?? RandomBackOffAsync;
    }

    /// <summary>
    /// The repository resolves the route; a repository double that cannot is refused here, when a batch needs it, rather
    /// than at construction (so a host with a double still starts).
    /// </summary>
    private IGatewayDatabaseResolver Resolver =>
        _repository as IGatewayDatabaseResolver
        ?? throw new InvalidOperationException($"{_repository.GetType().Name} cannot resolve the data source for a batch.");

    /// <inheritdoc />
    public async Task<AtomicBatchSupport> CheckAtomicSupportAsync(CancellationToken cancellationToken)
    {
        var database = GatewayWriteScope.Current?.Database ?? await Resolver.ResolveDatabaseAsync().ConfigureAwait(false);
        return await _topology.GetAsync(database.Client, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<T> RunPinnedAsync<T>(Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (GatewayWriteScope.Current is not null)
            return await work().ConfigureAwait(false);

        var database = await Resolver.ResolveDatabaseAsync().ConfigureAwait(false);
        using (GatewayWriteScope.Enter(new GatewayWriteScope(database)))
        {
            return await work().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<T> RunAtomicAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var scope = GatewayWriteScope.Current;
        if (scope is null)
            return RunPinnedAsync(() => RunAtomicAsync(work, cancellationToken));
        if (scope.InTransaction)
            throw new InvalidOperationException("A batch transaction cannot be nested.");
        return RunAttemptsAsync(scope, work, cancellationToken);
    }

    private async Task<T> RunAttemptsAsync<T>(GatewayWriteScope scope, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        var client = scope.Database.Client;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            using var session = await _sessions.StartAsync(client, cancellationToken).ConfigureAwait(false);
            StartTransaction(session, client);
            scope.BeginTransaction(session.Handle);
            T result;
            var commitSent = false;
            try
            {
                result = await work(cancellationToken).ConfigureAwait(false);
                commitSent = true;
                await CommitAsync(session).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Nothing of this attempt is kept: its deferred after-write work is dropped.
                var firstCommand = scope.SucceededSessionCalls == 0;
                scope.EndTransaction();
                if (!commitSent)
                    await AbortQuietlyAsync(session).ConfigureAwait(false);
                if (!await RetryAfterAsync(ex, attempt, client, new AttemptFailure(commitSent, firstCommand)).ConfigureAwait(false))
                    throw;
                continue;
            }

            await EnqueueAsync(scope.EndTransaction()).ConfigureAwait(false);
            return result;
        }

        // The last attempt either returns or throws: RetryAfterAsync never asks for a fifth one.
        throw new UnreachableException("A batch transaction ran out of attempts without a failure.");
    }

    /// <summary>Where an attempt failed: after its commit was sent, and whether no session call had succeeded before.</summary>
    private readonly record struct AttemptFailure(bool CommitSent, bool FirstCommand);

    /// <summary>
    /// After a failed attempt: true to run the batch again (a conflict before the last attempt, after the back-off);
    /// false to rethrow the attempt's exception unchanged (not a transaction failure, or already a batch-level one);
    /// otherwise throws the batch-level failure. An unclassified failure once the commit was sent (a timeout on a commit
    /// retry, a server error without a listed code or label) leaves the outcome unknown: never "nothing written".
    /// </summary>
    private async Task<bool> RetryAfterAsync(Exception exception, int attempt, IMongoClient client, AttemptFailure failed)
    {
        var failure = Classify(exception, failed.FirstCommand);
        if (failure is null)
        {
            if (failed.CommitSent)
                throw Failure(GatewayTransactionFailure.CommitUnknown, exception);
            return false;
        }
        if (failure == GatewayTransactionFailure.Conflict && attempt < MaxAttempts)
        {
            _logger.LogWarning("Batch transaction attempt {Attempt} conflicted ({ErrorType}); retrying", attempt, exception.GetType().Name);
            await _backOff(attempt).ConfigureAwait(false);
            return true;
        }
        if (failure == GatewayTransactionFailure.NotSupported)
            _topology.MarkNotAvailable(client);
        if (exception is GatewayTransactionException)
            return false;
        throw Failure(failure.Value, exception);
    }

    /// <summary>The driver refuses a transaction up front on a server it knows is standalone.</summary>
    private void StartTransaction(IGatewayTransactionSession session, IMongoClient client)
    {
        try
        {
            session.StartTransaction(AttemptOptions);
        }
        catch (NotSupportedException ex)
        {
            _topology.MarkNotAvailable(client);
            throw Failure(GatewayTransactionFailure.NotSupported, ex);
        }
    }

    /// <summary>
    /// Commits; an unknown outcome retries the commit only, at most 3 times, then throws
    /// <see cref="GatewayTransactionFailure.CommitUnknown"/>. Any other failure is thrown for the attempt to classify.
    /// </summary>
    private async Task CommitAsync(IGatewayTransactionSession session)
    {
        MongoException? unknown = null;
        for (var call = 1; call <= MaxCommitCalls; call++)
        {
            try
            {
                // Not cancellable: a commit cut short would leave the outcome unknown.
                await session.CommitTransactionAsync(CancellationToken.None).ConfigureAwait(false);
                return;
            }
            catch (MongoException ex) when (ex.HasErrorLabel(UnknownTransactionCommitResultLabel))
            {
                unknown = ex;
                _logger.LogWarning(ex, "Batch commit call {Call} of {MaxCalls} has an unknown outcome", call, MaxCommitCalls);
            }
        }

        throw Failure(GatewayTransactionFailure.CommitUnknown, unknown!);
    }

    private async Task AbortQuietlyAsync(IGatewayTransactionSession session)
    {
        try
        {
            await session.AbortTransactionAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The server drops an unfinished transaction anyway; the attempt's own failure is what counts.
            _logger.LogDebug(ex, "Aborting a batch transaction failed");
        }
    }

    private async Task EnqueueAsync(IReadOnlyList<Func<Task>> deferred)
    {
        foreach (var work in deferred)
        {
            if (_afterWrite is null)
                await work().ConfigureAwait(false);
            else
                await _afterWrite.EnqueueAsync(work).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The failure class of an attempt's exception, or null when it is not a transaction failure (rethrown unchanged).
    /// Codes win over the transient label: MongoDB labels <c>NoSuchTransaction</c> transient too.
    /// </summary>
    internal static GatewayTransactionFailure? Classify(Exception exception, bool firstTransactionCommand = true)
    {
        if (exception is GatewayTransactionException known)
            return known.Kind;
        if (exception is not MongoException mongo)
            return null;

        var (code, codeName) = ServerError(mongo);
        if (code is NoSuchTransactionCode or TransactionExceededLifetimeLimitSecondsCode)
            return GatewayTransactionFailure.Timeout;
        if (code is TransactionTooLargeCode or TransactionTooLargeForCacheCode || codeName == TransactionTooLargeForCacheCodeName)
            return GatewayTransactionFailure.TooLarge;
        // A refusal of the first transaction command is the source refusing transactions; later, it is an operation's error.
        if (code is IllegalOperationCode && firstTransactionCommand)
            return GatewayTransactionFailure.NotSupported;
        if (code is WriteConflictCode || mongo.HasErrorLabel(TransientTransactionErrorLabel))
            return GatewayTransactionFailure.Conflict;
        return null;
    }

    private static (int? Code, string? CodeName) ServerError(MongoException exception) => exception switch
    {
        MongoCommandException command => (command.Code, command.CodeName),
        MongoWriteException { WriteError: { } error } => (error.Code, null),
        MongoBulkWriteException { WriteErrors.Count: > 0 } bulk => (bulk.WriteErrors[0].Code, null),
        _ => (null, null),
    };

    /// <summary>The batch-level failure; the driver's exception is kept as the inner one (never shown to a caller).</summary>
    private static GatewayTransactionException Failure(GatewayTransactionFailure kind, Exception inner) => kind switch
    {
        GatewayTransactionFailure.Conflict => new(kind, "The transaction kept conflicting with other writes.", inner),
        GatewayTransactionFailure.Timeout => new(kind, "The transaction exceeded the data source's time limit.", inner),
        GatewayTransactionFailure.TooLarge => new(kind, "The transaction is too large for the data source.", inner),
        GatewayTransactionFailure.NotSupported => new(kind, "The data source does not support transactions.", inner),
        _ => new(kind, "The transaction's commit outcome is unknown.", inner),
    };

    /// <summary>A random 0–100 ms times the attempt number (spec §5).</summary>
    private static Task RandomBackOffAsync(int attempt) =>
        Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(0, 101) * attempt)); // NOSONAR S2245: jitter, not security
}

/// <summary>One transaction session (a seam for fault injection in tests).</summary>
internal interface IGatewayTransactionSession : IDisposable
{
    IClientSessionHandle Handle { get; }

    void StartTransaction(TransactionOptions options);

    Task CommitTransactionAsync(CancellationToken cancellationToken);

    Task AbortTransactionAsync(CancellationToken cancellationToken);
}

internal interface IGatewayTransactionSessionFactory
{
    Task<IGatewayTransactionSession> StartAsync(IMongoClient client, CancellationToken cancellationToken);
}

/// <summary>The driver's own session.</summary>
internal sealed class DriverTransactionSessionFactory : IGatewayTransactionSessionFactory
{
    internal static readonly DriverTransactionSessionFactory Instance = new();

    public async Task<IGatewayTransactionSession> StartAsync(IMongoClient client, CancellationToken cancellationToken) =>
        new DriverTransactionSession(await client.StartSessionAsync(cancellationToken: cancellationToken).ConfigureAwait(false));

    private sealed class DriverTransactionSession(IClientSessionHandle handle) : IGatewayTransactionSession
    {
        public IClientSessionHandle Handle { get; } = handle;

        public void StartTransaction(TransactionOptions options) => Handle.StartTransaction(options);

        public Task CommitTransactionAsync(CancellationToken cancellationToken) => Handle.CommitTransactionAsync(cancellationToken);

        public Task AbortTransactionAsync(CancellationToken cancellationToken) => Handle.AbortTransactionAsync(cancellationToken);

        public void Dispose() => Handle.Dispose();
    }
}
