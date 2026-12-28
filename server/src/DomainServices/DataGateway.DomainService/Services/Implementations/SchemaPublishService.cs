using System.Diagnostics;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Notifications;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Schemas;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Services;

public class SchemaPublishService : ISchemaPublishService
{
    /// <summary>How many published versions are kept to roll back to (the live one is always kept).</summary>
    public const int KeptVersions = 10;

    private const string ChangeLogCollectionName = $"{nameof(SchemaChangeLog)}s";

    private readonly SchemaAssembler _schemaAssembler;
    private readonly IPublishedSchemaValidator _validator;
    private readonly ISchemaSnapshotStore _snapshotStore;
    private readonly ISchemaVersionStore _versionStore;
    private readonly IDbRepository _repository;
    private readonly IEntityViewStore _viewStore;
    private readonly ILogger<SchemaPublishService> _logger;

    public SchemaPublishService(
        SchemaAssembler schemaAssembler,
        IPublishedSchemaValidator validator,
        ISchemaSnapshotStore snapshotStore,
        ISchemaVersionStore versionStore,
        IDbRepository repository,
        IEntityViewStore viewStore,
        ILogger<SchemaPublishService> logger)
    {
        _schemaAssembler = schemaAssembler ?? throw new ArgumentNullException(nameof(schemaAssembler));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _snapshotStore = snapshotStore ?? throw new ArgumentNullException(nameof(snapshotStore));
        _versionStore = versionStore ?? throw new ArgumentNullException(nameof(versionStore));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _viewStore = viewStore ?? throw new ArgumentNullException(nameof(viewStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<SchemaPublishResult> PublishAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        using var scope = SchemaLog.BeginScope(_logger, SchemaLog.Publish, tenantId);
        var started = Stopwatch.GetTimestamp();
        var step = "reading the pending changes";
        long? version = null;
        var isLive = false;
        try
        {
            // Capture the pending changes first: a change saved while this runs may not be in the
            // drafts read below, so it must stay pending.
            var pendingChangeLogIds = await GetUnadaptedChangeLogIdsAsync(tenantId);
            var (userId, maskedAddress) = SchemaLog.CurrentUser();
            _logger.LogInformation("Publishing the schema for tenant {TenantId}, requested by user {UserId} ({UserEmail}): {ChangeCount} pending changes",
                LogMasking.OneLine(tenantId), userId, maskedAddress, pendingChangeLogIds.Count);

            step = "reading the drafts";
            var source = await _schemaAssembler.ReadDraftSourceAsync(tenantId);

            // Pack before building: building modifies the definitions, and the snapshot must hold
            // exactly what was read. What is stored is then what was validated.
            step = "test-building the drafts";
            var content = SchemaSnapshotStore.Pack(source);
            var buildStarted = Stopwatch.GetTimestamp();
            EnsureBuilds(tenantId, source);
            var buildMs = SchemaLog.ElapsedMs(buildStarted);

            step = "allocating a version number";
            version = await _versionStore.AllocateAsync(tenantId, cancellationToken);

            step = "storing the snapshot";
            var manifest = await _snapshotStore.SaveAsync(tenantId, version.Value, content, SchemaSnapshotKind.Publish, pendingChangeLogIds, cancellationToken);
            await WriteViewsAsync(tenantId, version.Value, content);

            step = "making the version live";
            await _versionStore.MakeCurrentAsync(tenantId, version.Value, cancellationToken);
            isLive = true;

            step = "marking the published changes";
            await SetChangeLogsPublishedAsync(tenantId, pendingChangeLogIds, published: true);

            // Both handle and log their own failures; the publish has succeeded by now.
            await _versionStore.AnnounceAsync(tenantId, version.Value);
            await PruneAsync(tenantId, version.Value, cancellationToken);

            _logger.LogInformation("Published schema version {Version} for tenant {TenantId}: {SchemaCount} schemas, {ChangeCount} changes, {RawKb} KB stored as {CompressedKb} KB in {ChunkCount} chunks; test build {BuildMs} ms, total {ElapsedMs} ms",
                version, LogMasking.OneLine(tenantId), content.SchemaCount, pendingChangeLogIds.Count, ToKb(content.RawSizeBytes),
                ToKb(content.CompressedBytes.LongLength), manifest.ChunkCount, buildMs, SchemaLog.ElapsedMs(started));
            return new SchemaPublishResult(version.Value, pendingChangeLogIds.Count);
        }
        catch (SchemaPublishException)
        {
            // The drafts do not build: an expected outcome, logged where it is detected.
            throw;
        }
        catch (Exception ex)
        {
            LogPublishFailure(ex, tenantId, step, version, isLive);
            throw;
        }
    }

    public async Task<SchemaRollbackResult> RollbackAsync(string tenantId, long version, CancellationToken cancellationToken = default)
    {
        using var scope = SchemaLog.BeginScope(_logger, SchemaLog.Rollback, tenantId, version);
        var (userId, maskedAddress) = SchemaLog.CurrentUser();

        if (!await _snapshotStore.ExistsAsync(tenantId, version, cancellationToken))
        {
            _logger.LogWarning("Rollback of tenant {TenantId} to schema version {Version}, requested by user {UserId} ({UserEmail}), refused: that version is not kept",
                LogMasking.OneLine(tenantId), version, userId, maskedAddress);
            throw new SchemaVersionNotFoundException(version);
        }

        var previousVersion = await _versionStore.GetAsync(tenantId, cancellationToken);
        if (previousVersion == version)
        {
            _logger.LogInformation("Rollback of tenant {TenantId} to schema version {Version}, requested by user {UserId} ({UserEmail}): already live, nothing changed",
                LogMasking.OneLine(tenantId), version, userId, maskedAddress);
            return new SchemaRollbackResult(version, previousVersion);
        }

        await _versionStore.SetCurrentAsync(tenantId, version, cancellationToken);
        var reopenedCount = await MatchPendingChangesToLiveVersionAsync(tenantId, version, cancellationToken);
        await _versionStore.AnnounceAsync(tenantId, version);

        _logger.LogInformation("Rolled back the schema for tenant {TenantId} from version {PreviousVersion} to {Version}, requested by user {UserId} ({UserEmail}); {ReopenedCount} changes it does not include are pending again",
            LogMasking.OneLine(tenantId), previousVersion, version, userId, maskedAddress, reopenedCount);
        return new SchemaRollbackResult(version, previousVersion);
    }

    /// <summary>
    /// After a rollback, makes the pending changes describe the difference between the drafts and
    /// the live version again. A change is published when the live version or an older kept one
    /// included it; a change only newer versions included is pending again, because the drafts
    /// still have it but the live schema does not. Versions older than the kept ones are older than
    /// any rollback target, so their changes stay published. Rolling forward again publishes them.
    /// Best effort: the rollback has succeeded by now, so a failure is logged and leaves the
    /// pending count as it was. Returns how many changes are pending again.
    /// </summary>
    private async Task<int> MatchPendingChangesToLiveVersionAsync(string tenantId, long version, CancellationToken cancellationToken)
    {
        try
        {
            // No limit: the live version is kept even when it is older than the newest ten.
            var manifests = await _snapshotStore.ListAsync(tenantId, 0, cancellationToken);
            var includedByLive = manifests
                .Where(m => m.Version <= version)
                .SelectMany(m => m.ChangeLogIds)
                .ToHashSet(StringComparer.Ordinal);
            var notIncludedByLive = manifests
                .Where(m => m.Version > version)
                .SelectMany(m => m.ChangeLogIds)
                .Where(id => !includedByLive.Contains(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            await SetChangeLogsPublishedAsync(tenantId, includedByLive, published: true);
            await SetChangeLogsPublishedAsync(tenantId, notIncludedByLive, published: false);
            return notIncludedByLive.Count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Rolled back tenant {TenantId} to schema version {Version}, but could not mark the changes it does not include as pending; the pending count is stale until the next publish",
                LogMasking.OneLine(tenantId), version);
            return 0;
        }
    }

    private async Task SetChangeLogsPublishedAsync(string tenantId, IReadOnlyCollection<string> changeLogIds, bool published)
    {
        if (changeLogIds.Count == 0)
        {
            return;
        }

        var filter = new BsonDocument(GraphQlConstant.DbEntityIdFieldName,
            new BsonDocument("$in", new BsonArray(changeLogIds)));
        var update = new BsonDocument(nameof(SchemaChangeLog.DoesServerAdaptChanges), published);
        await _repository.UpdateManyAsync(ChangeLogCollectionName, filter, update, tenantId);
    }

    public async Task<SchemaVersionHistory> GetHistoryAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        var currentVersion = await _versionStore.GetAsync(tenantId, cancellationToken);
        var snapshots = await _snapshotStore.ListAsync(tenantId, KeptVersions, cancellationToken);

        var versions = snapshots
            .Select(s => new SchemaVersionSummary(
                s.Version,
                s.Kind.ToString(),
                s.PublishedDate,
                s.PublishedByName,
                s.ChangeLogIds.Count,
                s.SchemaCount,
                s.Version == currentVersion))
            .ToList();
        return new SchemaVersionHistory(currentVersion, versions);
    }

    public async Task<(long Version, SchemaSource Source)> BootstrapAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        using var scope = SchemaLog.BeginScope(_logger, SchemaLog.Bootstrap, tenantId);
        var source = await _schemaAssembler.ReadDraftSourceAsync(tenantId);
        var content = SchemaSnapshotStore.Pack(source);

        var version = await _versionStore.AllocateAsync(tenantId, cancellationToken);
        await _snapshotStore.SaveAsync(tenantId, version, content, SchemaSnapshotKind.Bootstrap, [], cancellationToken);
        await WriteViewsAsync(tenantId, version, content);

        // Pods that bootstrap at the same moment each store a copy of the same drafts; the highest
        // version wins and the others are never served.
        var currentVersion = await _versionStore.MakeCurrentAsync(tenantId, version, cancellationToken);
        await _versionStore.AnnounceAsync(tenantId, currentVersion);
        await PruneAsync(tenantId, currentVersion, cancellationToken);

        _logger.LogInformation("Created first published schema version {Version} for tenant {TenantId} from its drafts: {SchemaCount} schemas, {CompressedKb} KB; live version is {LiveVersion}",
            version, LogMasking.OneLine(tenantId), content.SchemaCount, ToKb(content.CompressedBytes.LongLength), currentVersion);
        return (version, source);
    }

    /// <summary>
    /// Stores the per-entity views of the version just saved, before it can become live. Built from a
    /// fresh copy of the stored content, because building modifies the definitions. Best effort: a
    /// missing view is built on first use, so a failure only costs that.
    /// </summary>
    private async Task WriteViewsAsync(string tenantId, long version, SchemaSnapshotContent content)
    {
        try
        {
            await _viewStore.WriteAsync(tenantId, version, SchemaSnapshotStore.Unpack(content.CompressedBytes));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not store the entity views of schema version {Version} for tenant {TenantId}; they are built when first needed", version, LogMasking.OneLine(tenantId));
        }
    }

    private async Task PruneAsync(string tenantId, long liveVersion, CancellationToken cancellationToken)
    {
        try
        {
            var deleted = await _snapshotStore.PruneAsync(tenantId, KeptVersions, liveVersion, cancellationToken);
            if (deleted > 0)
            {
                _logger.LogInformation("Deleted {Count} old published schema versions for tenant {TenantId}; the newest {Kept} and the live version {Version} are kept",
                    deleted, LogMasking.OneLine(tenantId), KeptVersions, liveVersion);
            }
        }
        catch (Exception ex)
        {
            // Old versions are retried at the next publish; the publish itself has succeeded.
            _logger.LogWarning(ex, "Could not delete old published schema versions for tenant {TenantId}; retried at the next publish", LogMasking.OneLine(tenantId));
        }

        try
        {
            // The versions still listed keep their views; the views of every other version go with them.
            var kept = (await _snapshotStore.ListAsync(tenantId, 0, cancellationToken)).Select(m => m.Version).ToList();
            await _viewStore.DeleteExceptAsync(tenantId, kept);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not delete the entity views of old published schema versions for tenant {TenantId}; retried at the next publish", LogMasking.OneLine(tenantId));
        }
    }

    private void EnsureBuilds(string tenantId, SchemaSource source)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            _validator.Validate(tenantId, source);
        }
        catch (Exception ex)
        {
            // Not a fault of the service: the admin is shown the reason. Logged so support can see it too.
            _logger.LogWarning(ex, "Schema for tenant {TenantId} does not build ({SchemaCount} schemas, checked in {BuildMs} ms); nothing was published",
                LogMasking.OneLine(tenantId), source.SchemaDefinitions.Count, SchemaLog.ElapsedMs(started));
            throw new SchemaPublishException($"The schema could not be published because it does not build: {ex.Message}", ex);
        }
    }

    private void LogPublishFailure(Exception ex, string tenantId, string step, long? version, bool isLive)
    {
        if (version is null)
        {
            _logger.LogError(ex, "Publishing the schema for tenant {TenantId} failed while {Step}; nothing was published",
                LogMasking.OneLine(tenantId), step);
        }
        else if (!isLive)
        {
            _logger.LogError(ex, "Publishing the schema for tenant {TenantId} failed while {Step}; version {Version} was not made live and the live version is unchanged",
                LogMasking.OneLine(tenantId), step, version);
        }
        else
        {
            _logger.LogError(ex, "Publishing the schema for tenant {TenantId} failed while {Step}; version {Version} is live, but its changes still show as unpublished until the next publish",
                LogMasking.OneLine(tenantId), step, version);
        }
    }

    private static double ToKb(long bytes) => Math.Round(bytes / 1024d, 1);

    private async Task<List<string>> GetUnadaptedChangeLogIdsAsync(string tenantId)
    {
        var filter = Builders<SchemaChangeLog>.Filter.Eq(log => log.DoesServerAdaptChanges, false);
        var pending = await _repository.GetItemsAsync<SchemaChangeLog, SchemaChangeLog>(filter, null, tenantId);
        return pending.Select(log => log.ItemId).ToList();
    }
}
