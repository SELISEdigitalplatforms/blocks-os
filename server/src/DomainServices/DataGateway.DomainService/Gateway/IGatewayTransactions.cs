namespace DataGateway.DomainService.Gateway;

/// <summary>
/// Store-neutral transactions for the REST batch (data gateway batch spec §6.5). The REST layer references no store
/// types, so everything it needs to run a batch on one data source, with or without a transaction, is here. MongoDB is
/// the only implementation today (<c>MongoGatewayTransactions</c>); a later store (PostgreSQL, #122 Phase 4) adds its own.
/// </summary>
public interface IGatewayTransactions
{
    /// <summary>
    /// Whether the data source of the current scope (the pinned one inside <see cref="RunPinnedAsync{T}"/>, else the
    /// tenant's current one) can run all-or-nothing batches. A definite answer is cached with the store client; a source
    /// that cannot be reached throws (and nothing is cached).
    /// </summary>
    Task<AtomicBatchSupport> CheckAtomicSupportAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="work"/> with the tenant's data source resolved once and used by every repository call it
    /// makes, without a transaction. Writes and their after-write work behave exactly as outside a batch.
    /// </summary>
    Task<T> RunPinnedAsync<T>(Func<Task<T>> work);

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction on the pinned data source (pinning it first when no
    /// <see cref="RunPinnedAsync{T}"/> scope is open), calling it once per attempt. After-write work (events, webhooks,
    /// notifications) is held while the transaction runs and enqueued in order only after a confirmed commit; it is
    /// discarded on abort, retry and an unknown commit outcome.
    /// <list type="bullet">
    /// <item>A store conflict (or <paramref name="work"/> throwing <see cref="GatewayTransactionException"/> of kind
    /// <see cref="GatewayTransactionFailure.Conflict"/>) retries the whole attempt, at most 3 times, then throws
    /// <see cref="GatewayTransactionFailure.Conflict"/>.</item>
    /// <item>The store's lifetime and size limits throw <see cref="GatewayTransactionFailure.Timeout"/> /
    /// <see cref="GatewayTransactionFailure.TooLarge"/>; a source refusing transactions
    /// <see cref="GatewayTransactionFailure.NotSupported"/>; a commit whose outcome stays unknown after 3 commit
    /// retries <see cref="GatewayTransactionFailure.CommitUnknown"/>. None of these is retried.</item>
    /// <item>Any other exception from <paramref name="work"/> aborts the transaction and is rethrown unchanged, without
    /// a retry.</item>
    /// </list>
    /// </summary>
    Task<T> RunAtomicAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}

public enum AtomicBatchSupport
{
    Available,
    NotAvailable,
}

public enum GatewayTransactionFailure
{
    NotSupported,
    Conflict,
    Timeout,
    TooLarge,
    CommitUnknown,
}

/// <summary>A transaction that failed as a whole (spec §6.5 retries); the store's own exception, if any, is inner.</summary>
public sealed class GatewayTransactionException(GatewayTransactionFailure kind, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public GatewayTransactionFailure Kind { get; } = kind;
}
