using System.Collections.Concurrent;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace Mail.DomainService.MailboxSync;

/// <summary>What <see cref="IInboundMailIndex.EnsureAsync"/> settled for a tenant.</summary>
public enum InboundMailIndexState
{
    /// <summary>The index exists (created now, or already there).</summary>
    Present,

    /// <summary>The tenant already has two inbound rows of one mail: synced without the index.</summary>
    SkippedDuplicates,

    /// <summary>An index of another name or other options is in the way: synced without this one.</summary>
    SkippedConflict,

    /// <summary>The database refused the build for another reason (a permission error, say): synced without it.</summary>
    SkippedError,
}

/// <summary>The partial unique index on a tenant's inbound mail (design §9.2).</summary>
public interface IInboundMailIndex
{
    /// <summary>
    /// Creates the index in the tenant's <c>MailBoxEntitys</c> if it is not there. Once settled for a tenant (present
    /// or skipped, whatever the database's refusal) the answer is remembered for the life of the process, so a skipped
    /// tenant is retried at the next process start only. Throws only when it could not tell (the
    /// database did not answer, no command error): the caller syncs without it and asks again next pass.
    /// </summary>
    Task<InboundMailIndexState> EnsureAsync(string tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// <c>{MessageId: 1}</c>, unique, <c>partialFilterExpression {IsInbound: true}</c>, on each tenant's
/// <c>MailBoxEntitys</c>: one inbound row per mail per tenant, the old service's own rule (its "already stored?"
/// check looks at the whole tenant, whichever mailbox the mail came to).
/// </summary>
/// <remarks>
/// <para>
/// The collection is production data the old MailBoxSyncService and the Api also use, so this is additive only. The
/// index build reads every inbound row and changes none: when two of them already hold one mail,
/// MongoDB refuses the build (duplicate key) and leaves no index behind. That tenant then logs one Warning and is
/// synced without the index; nothing is deleted or rewritten to make room for it.
/// </para>
/// <para>
/// Only inbound rows are covered. SES outgoing status rows share a mail's <c>MessageId</c> (one per recipient and
/// event) but have no configuration and <c>IsInbound: false</c>, so they are outside the index and insert as before.
/// </para>
/// </remarks>
public sealed partial class InboundMailIndex(IDbContextProvider dbContextProvider, ILogger<InboundMailIndex> logger) : IInboundMailIndex
{
    public const string Name = "MessageId_1_inbound_unique";

    private const string CollectionName = nameof(MailBoxEntity) + "s";
    private const int DuplicateKey = 11000;
    private const int IndexOptionsConflict = 85;
    private const int IndexKeySpecsConflict = 86;

    private static readonly CreateIndexModel<MailBoxEntity> Model = new(
        Builders<MailBoxEntity>.IndexKeys.Ascending(m => m.MessageId),
        new CreateIndexOptions<MailBoxEntity>
        {
            Name = Name,
            Unique = true,
            PartialFilterExpression = Builders<MailBoxEntity>.Filter.Eq(m => m.IsInbound, true),
        });

    private readonly ConcurrentDictionary<string, InboundMailIndexState> _settled = new(StringComparer.Ordinal);

    public async Task<InboundMailIndexState> EnsureAsync(string tenantId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        if (_settled.TryGetValue(tenantId, out var settled))
        {
            return settled;
        }

        var collection = dbContextProvider.GetDatabase(tenantId).GetCollection<MailBoxEntity>(CollectionName);
        try
        {
            // createIndexes is a no-op when the same index already exists (another replica, an earlier run).
            await collection.Indexes.CreateOneAsync(Model, cancellationToken: cancellationToken).ConfigureAwait(false);
            return _settled[tenantId] = InboundMailIndexState.Present;
        }
        catch (MongoCommandException ex) when (ex.Code == DuplicateKey)
        {
            if (_settled.TryAdd(tenantId, InboundMailIndexState.SkippedDuplicates))
            {
                LogDuplicates(logger, tenantId, Name);
            }

            return InboundMailIndexState.SkippedDuplicates;
        }
        catch (MongoCommandException ex) when (ex.Code is IndexOptionsConflict or IndexKeySpecsConflict)
        {
            if (_settled.TryAdd(tenantId, InboundMailIndexState.SkippedConflict))
            {
                LogConflict(logger, tenantId, Name, ex.CodeName);
            }

            return InboundMailIndexState.SkippedConflict;
        }
        catch (MongoCommandException ex)
        {
            // Any other refusal (code 13 Unauthorized, say): remembered too, so one Warning per tenant per process.
            if (_settled.TryAdd(tenantId, InboundMailIndexState.SkippedError))
            {
                LogRefused(logger, tenantId, Name, ex.CodeName, ex.Code);
            }

            return InboundMailIndexState.SkippedError;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Tenant '{TenantId}' already has inbound mail stored twice; index {IndexName} is not created there and its mailboxes sync without it. No row was changed.")]
    private static partial void LogDuplicates(ILogger logger, string tenantId, string indexName);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Tenant '{TenantId}': the database refused to create index {IndexName} ({CodeName}, code {Code}); its mailboxes sync without it and the build is not retried until the process restarts. No row was changed.")]
    private static partial void LogRefused(ILogger logger, string tenantId, string indexName, string codeName, int code);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Tenant '{TenantId}' has an index in the way of {IndexName} ({CodeName}); its mailboxes sync without it. No index or row was changed.")]
    private static partial void LogConflict(ILogger logger, string tenantId, string indexName, string codeName);
}
