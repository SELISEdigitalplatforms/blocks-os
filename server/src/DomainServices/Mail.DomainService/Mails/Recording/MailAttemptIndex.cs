using System.Collections.Concurrent;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace Mail.DomainService.Mails.Recording;

/// <summary>What <see cref="IMailAttemptIndex.EnsureAsync"/> settled for a tenant.</summary>
public enum MailAttemptIndexState
{
    /// <summary>Both indexes exist (created now, or already there).</summary>
    Present,

    /// <summary>The database refused at least one of them (an index in the way, a permission, a duplicate): reads and writes go on without it.</summary>
    Refused,
}

/// <summary>
/// The two non-unique indexes the mailbox reads look a mail up by: <c>{MailId: 1}</c> and <c>{MessageId: 1}</c> on each
/// tenant's <c>MailBoxEntitys</c> (story #373, spec §6.3).
/// </summary>
public interface IMailAttemptIndex
{
    /// <summary>
    /// Starts <see cref="EnsureAsync"/> for <paramref name="tenantId"/> in the background, unless the tenant is
    /// already settled or an ensure for it is already running. Never waits and never throws.
    /// </summary>
    void EnsureInBackground(string tenantId);

    /// <summary>
    /// Creates both indexes in the tenant's <c>MailBoxEntitys</c> if they are not there. <see cref="MailAttemptIndexState.Present"/>
    /// and a refusal by the database are remembered for the life of the process; anything else (a timeout, a lost
    /// connection) is not, and is thrown, so the next attempt row in that tenant tries again.
    /// </summary>
    Task<MailAttemptIndexState> EnsureAsync(string tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// Additive only: no existing index or row is changed. <c>MessageId_1</c> has the key of the inbound partial unique
/// index (<c>MessageId_1_inbound_unique</c>); MongoDB keeps both because their names and options differ.
/// </summary>
public sealed partial class MailAttemptIndex(IDbContextProvider dbContextProvider, ILogger<MailAttemptIndex> logger) : IMailAttemptIndex
{
    public const string MailIdIndexName = "MailId_1";
    public const string MessageIdIndexName = "MessageId_1";

    private const string CollectionName = nameof(MailBoxEntity) + "s";
    private const int Unauthorized = 13;
    private const int IndexOptionsConflict = 85;
    private const int IndexKeySpecsConflict = 86;
    private const int DuplicateKey = 11000;

    private static readonly CreateIndexModel<MailBoxEntity>[] Models =
    [
        new(Builders<MailBoxEntity>.IndexKeys.Ascending(m => m.MailId), new CreateIndexOptions { Name = MailIdIndexName }),
        new(Builders<MailBoxEntity>.IndexKeys.Ascending(m => m.MessageId), new CreateIndexOptions { Name = MessageIdIndexName }),
    ];

    private readonly ConcurrentDictionary<string, MailAttemptIndexState> _settled = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _running = new(StringComparer.Ordinal);

    public void EnsureInBackground(string tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || _settled.ContainsKey(tenantId) || !_running.TryAdd(tenantId, 0))
        {
            return;
        }

        _ = Task.Run(() => EnsureOnceAsync(tenantId));
    }

    private async Task EnsureOnceAsync(string tenantId)
    {
        try
        {
            await EnsureAsync(tenantId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Not remembered: the next attempt row in this tenant starts the ensure again.
            LogNotSettled(logger, ex, tenantId, ex.GetType().Name);
        }
        finally
        {
            _running.TryRemove(tenantId, out _);
        }
    }

    public async Task<MailAttemptIndexState> EnsureAsync(string tenantId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        if (_settled.TryGetValue(tenantId, out var settled))
        {
            return settled;
        }

        var collection = dbContextProvider.GetDatabase(tenantId).GetCollection<MailBoxEntity>(CollectionName);
        var refusals = new List<string>(Models.Length);
        foreach (var model in Models)
        {
            try
            {
                // createIndexes is a no-op when the same index already exists (another replica, an earlier run).
                await collection.Indexes.CreateOneAsync(model, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (MongoCommandException ex) when (ex.Code is DuplicateKey or IndexOptionsConflict or IndexKeySpecsConflict or Unauthorized)
            {
                refusals.Add($"{model.Options.Name} ({ex.CodeName}, code {ex.Code})");
            }
        }

        var state = refusals.Count == 0 ? MailAttemptIndexState.Present : MailAttemptIndexState.Refused;
        // One warning per tenant (C5), written only by the call that settles it.
        if (_settled.TryAdd(tenantId, state))
        {
            if (refusals.Count > 0)
            {
                LogRefused(logger, tenantId, string.Join(", ", refusals));
            }

            return state;
        }

        return _settled[tenantId];
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Tenant '{TenantId}': the database refused to create the mail attempt index(es) {Refusals}; mails are recorded and read without them, and the build is not retried until the process restarts. No index or row was changed.")]
    private static partial void LogRefused(ILogger logger, string tenantId, string refusals);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Tenant '{TenantId}': the mail attempt indexes could not be ensured ({ExceptionType}); the next recorded attempt in this tenant tries again.")]
    private static partial void LogNotSettled(ILogger logger, Exception exception, string tenantId, string exceptionType);
}
