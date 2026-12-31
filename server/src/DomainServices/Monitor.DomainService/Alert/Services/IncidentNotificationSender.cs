using System.Collections.Concurrent;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Monitor;
using Microsoft.Extensions.Logging;
using Monitor.DomainService.Shared.DataAccess;
using Monitor.DomainService.Shared.Utilities;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Monitor.DomainService.Alert.Services;

/// <summary>
/// Sends the in-app notifications of incidents the standalone monitor service (repo blocks-monitor) saved. That service
/// sends the mails itself, but notifications go through Blocks.
/// </summary>
public interface IIncidentNotificationSender
{
    /// <summary>Sends what is waiting, once. Failures of single notifications are logged and tried again later.</summary>
    Task SendWaitingAsync(CancellationToken ct);
}

/// <remarks>
/// The standalone service marks an incident with <see cref="WaitingField"/>: <see cref="Down"/> when it opens one,
/// <see cref="Up"/> when it closes one. This class removes the mark once the notification is sent, so the marks survive a
/// time in which Blocks is down. An incident the Api closed itself is not marked <see cref="Up"/>: the Api notifies then.
/// Only the latest state of a monitor is sent, so after a time without this class nobody reads "resolved" while the monitor
/// is down again.
/// Only one worker may call it at a time (the leader). A crash, or a change of the leader while some are being sent, can
/// repeat those few.
/// </remarks>
public sealed class IncidentNotificationSender : IIncidentNotificationSender
{
    /// <summary>Written by blocks-monitor (<c>MongoMonitorStore.NotificationsUnsent</c>); not a field of the Genesis entity.</summary>
    public const string WaitingField = "NotificationsUnsent";
    public const string Down = "Down";
    public const string Up = "Up";

    /// <summary>An older notification would only confuse, for example after Blocks was down for days.</summary>
    internal static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    /// <summary>Waits between the tries of one notification. The last one repeats until <see cref="MaxAge"/>.</summary>
    internal static readonly TimeSpan[] RetryAfter =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    private static readonly TimeSpan _indexRetry = TimeSpan.FromMinutes(10);

    private const string CallSite = "IncidentNotificationSender.SendWaitingAsync";
    private const int Parallel = 8;

    private readonly IMongoCollection<MonitorIncident> _incidents;
    private readonly IMongoCollection<MonitorConfiguration> _monitors;
    private readonly IMonitorDataAccess _access;
    private readonly NotificationAlertService _notifications;
    private readonly TimeProvider _time;
    private readonly ILogger<IncidentNotificationSender> _logger;

    private readonly ConcurrentDictionary<(string IncidentId, string Kind), (int Tries, DateTimeOffset Next)> _failed = new();

    /// <summary>Sent, but the mark could not be removed: only that is tried again.</summary>
    private readonly ConcurrentDictionary<(string IncidentId, string Kind), bool> _sent = new();
    private DateTimeOffset _indexNext = DateTimeOffset.MinValue;

    public IncidentNotificationSender(
        IDbContextProvider dbContextProvider,
        IBlocksSecret blocksSecret,
        IMonitorDataAccess access,
        NotificationAlertService notifications,
        ILogger<IncidentNotificationSender> logger,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(dbContextProvider);
        ArgumentNullException.ThrowIfNull(blocksSecret);
        var db = dbContextProvider.GetDatabase(blocksSecret.DatabaseConnectionString, blocksSecret.RootDatabaseName);
        _incidents = db.GetCollection<MonitorIncident>("MonitorIncidents");
        _monitors = db.GetCollection<MonitorConfiguration>("MonitorConfigurations");
        _access = access;
        _notifications = notifications;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public async Task SendWaitingAsync(CancellationToken ct)
    {
        await EnsureIndexAsync(ct).ConfigureAwait(false);
        var waiting = new List<(MonitorIncident Incident, string Kind)>();
        foreach (var kind in new[] { Down, Up })
        {
            var found = await FindAsync(new BsonDocument(WaitingField, kind), ct).ConfigureAwait(false);
            waiting.AddRange(found.Select(i => (i, kind)));
        }

        // A mark somebody else removed needs no memory here.
        var present = waiting.Select(w => (w.Incident.ItemId, w.Kind)).ToHashSet();
        foreach (var key in _failed.Keys.Where(k => !present.Contains(k))) _failed.TryRemove(key, out _);
        foreach (var key in _sent.Keys.Where(k => !present.Contains(k))) _sent.TryRemove(key, out _);

        await System.Threading.Tasks.Parallel.ForEachAsync(waiting, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct },
            async (item, _) => await HandleAsync(item.Incident.ItemId, item.Kind).ConfigureAwait(false)).ConfigureAwait(false);
    }

    private async Task<List<MonitorIncident>> FindAsync(FilterDefinition<MonitorIncident> filter, CancellationToken ct = default)
    {
        var scope = await _access.ReadAsync(MonitorSchemas.MonitorIncident, filter, CallSite, useProjection: false).ConfigureAwait(false);
        return scope.Granted ? await scope.Apply(_incidents).SortBy(i => i.StartTime).ToListAsync(ct).ConfigureAwait(false) : [];
    }

    /// <summary>Not cancelled halfway: a notification that is out should also lose its mark.</summary>
    private async Task HandleAsync(string incidentId, string kind)
    {
        var key = (incidentId, kind);
        var now = _time.GetUtcNow();
        if (_failed.TryGetValue(key, out var failed) && now < failed.Next) return;

        string? errorType = null;
        try
        {
            if (!_sent.ContainsKey(key))
            {
                // Read again: others may have been sent before this one for minutes, and the Api closes incidents too.
                var incident = (await FindAsync(new BsonDocument { ["_id"] = incidentId, [WaitingField] = kind }).ConfigureAwait(false)).FirstOrDefault();
                if (incident is null) return;
                if (await IsWantedAsync(incident, kind, now.UtcDateTime).ConfigureAwait(false))
                {
                    var monitor = await _monitors.Find(m => m.ItemId == incident.MonitorId).FirstOrDefaultAsync().ConfigureAwait(false);
                    // Null: the monitor was deleted meanwhile, nobody waits for this any more.
                    if (monitor is not null && !await _notifications.HandleNotificationAlertAsync(monitor, incident).ConfigureAwait(false))
                    {
                        LaterAgain(key, now, "not accepted");
                        return;
                    }
                }

                _sent[key] = true;
            }

            await RemoveMarkAsync(incidentId, kind).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            // Only the type name leaves the catch: the exception itself is never logged (C20).
            errorType = ex.GetType().Name;
        }

        LaterAgain(key, now, errorType);
    }

    private async Task<bool> IsWantedAsync(MonitorIncident incident, string kind, DateTime now)
    {
        // Its end is marked too, or the Api notified about it.
        if (kind == Down && incident.IsResolved) return false;
        var at = kind == Up ? incident.EndTime ?? incident.StartTime : incident.StartTime;
        if (now - at.ToUniversalTime() > MaxAge)
        {
            _logger.LogWarning("{Kind} notification of incident {IncidentId} dropped: too old", kind, LogValue.Clean(incident.ItemId));
            return false;
        }

        // "Resolved" would only mislead when the monitor went down again since.
        return kind == Down || (await FindAsync(Builders<MonitorIncident>.Filter.Eq(i => i.MonitorId, incident.MonitorId)
            & Builders<MonitorIncident>.Filter.Gt(i => i.StartTime, incident.StartTime)).ConfigureAwait(false)).Count == 0;
    }

    private void LaterAgain((string IncidentId, string Kind) key, DateTimeOffset now, string reason)
    {
        var tries = _failed.TryGetValue(key, out var failed) ? failed.Tries + 1 : 1;
        var wait = RetryAfter[Math.Min(tries, RetryAfter.Length) - 1];
        _failed[key] = (tries, now + wait);
        _logger.LogWarning("{Kind} notification of incident {IncidentId} failed ({Reason}); trying again in {Wait}", key.Kind, LogValue.Clean(key.IncidentId), reason, wait);
    }

    private async Task RemoveMarkAsync(string incidentId, string kind)
    {
        var filter = await _access.EditFilterAsync(MonitorSchemas.MonitorIncident, Builders<MonitorIncident>.Filter.Eq(i => i.ItemId, incidentId), CallSite).ConfigureAwait(false);
        if (filter is null) return;
        await _incidents.UpdateOneAsync(filter,
            new BsonDocumentUpdateDefinition<MonitorIncident>(new BsonDocument("$pull", new BsonDocument(WaitingField, kind)))).ConfigureAwait(false);
    }

    /// <summary>
    /// Sparse, so it holds only incidents that were marked once: looking every few seconds then costs next to nothing,
    /// however many incidents there are. Without it everything still works, only slower.
    /// </summary>
    private async Task EnsureIndexAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (now < _indexNext) return;
        try
        {
            await _incidents.Indexes.CreateOneAsync(new CreateIndexModel<MonitorIncident>(
                new BsonDocumentIndexKeysDefinition<MonitorIncident>(new BsonDocument(WaitingField, 1)),
                new CreateIndexOptions { Name = WaitingField + "_sparse", Sparse = true }), cancellationToken: ct).ConfigureAwait(false);
            _indexNext = DateTimeOffset.MaxValue;
        }
        catch (Exception ex) when (ex is MongoException or TimeoutException)
        {
            _indexNext = now + _indexRetry;
            _logger.LogWarning("The index for waiting notifications could not be created ({ErrorType})", ex.GetType().Name);
        }
    }
}
