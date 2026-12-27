using Monitor.DomainService.Shared.Utilities;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Blocks.Genesis;
using Monitor.DomainService.Shared.DataAccess;
using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Alert.Services;

namespace Monitor.DomainService.Health.Services
{
    public class HealthIncidentService
    {
        private const string CreateIncidentCallSite = "HealthIncidentService.CreateIncidentAsync";

        /// <summary>One create at a time per monitor in this process (every instance of the service shares it).</summary>
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> CreateGates = new(StringComparer.Ordinal);

        private readonly ILogger<HealthIncidentService> _logger;
        private readonly IMongoCollection<MonitorIncident> _incidentCollection;
        private readonly IMongoCollection<MonitorConfiguration> _healthConfigCollection;
        private readonly HealthConfigurationRepoService _healthConfigurationRepoService;
        private readonly EmailAlertService _emailAlertService;
        private readonly NotificationAlertService _notificationAlertService;
        private readonly IMonitorDataAccess _access;

        public HealthIncidentService(
            ILogger<HealthIncidentService> logger,
            IDbContextProvider dbContextProvider,
            HealthConfigurationRepoService healthConfigurationRepoService,
            EmailAlertService emailAlertService,
            NotificationAlertService notificationAlertService,
            IBlocksSecret blocksSecret,
            IMonitorDataAccess access)
        {
            _access = access;
            var db = dbContextProvider.GetDatabase(blocksSecret.DatabaseConnectionString, blocksSecret.RootDatabaseName);

            _logger = logger;
            _healthConfigurationRepoService = healthConfigurationRepoService;
            _emailAlertService = emailAlertService;
            _notificationAlertService = notificationAlertService;
            _incidentCollection = db.GetCollection<MonitorIncident>("MonitorIncidents");
            _healthConfigCollection = db.GetCollection<MonitorConfiguration>("MonitorConfigurations");
        }

        /// <summary>
        /// Creates a new incident when a monitored service is detected as DOWN.
        /// Skips if there is already an unresolved one.
        /// </summary>
        public async Task HandleIncidentAsync(string itemId)
        {
            if (string.IsNullOrEmpty(itemId))
            {
                _logger.LogWarning("[HealthCheck] HandleIncidentAsync called with empty itemId.");
                return;
            }

            var existingIncident = await FindOpenIncidentAsync(itemId, "HealthIncidentService.HandleIncidentAsync");

            if (existingIncident == null)
            {
                return;
            }

            var healthConfiguration = await _healthConfigurationRepoService.GetConfigurationAsync(itemId);
            if (healthConfiguration == null)
            {
                _logger.LogWarning("[HealthCheck] MonitorConfiguration not found for {ItemId}. Cannot resolve incident.", LogValue.Clean(itemId));
                return;
            }

            await ResolveIncidentAsync(healthConfiguration);

            _logger.LogInformation("[HealthCheck] Resolved incident for {ItemId}.", LogValue.Clean(itemId));
        }

        /// <summary>
        /// Creates a new incident when a monitored service is detected as DOWN.
        /// Skips if there is already an unresolved one.
        /// </summary>
        public virtual async Task CreateIncidentAsync(MonitorConfiguration config)
        {
            if (config == null)
            {
                _logger.LogWarning("Null MonitorConfiguration provided to CreateIncidentAsync");
                return;
            }

            _logger.LogInformation("Incident triggered for {HealthName}", config.Name);

            var gate = CreateGates.GetOrAdd(config.ItemId ?? string.Empty, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                _logger.LogInformation("Creating incident for {HealthName}", config.Name);

                var existingIncident = await FindOpenIncidentAsync(config.ItemId, CreateIncidentCallSite);

                if (existingIncident is not null)
                {
                    return;
                }
                var incident = new MonitorIncident
                {
                    ItemId = Guid.NewGuid().ToString(),
                    MonitorId = config.ItemId,
                    MonitorName = config.Name,
                    MonitorUrl = config.Url,
                    MonitorConfigurationType = config.MonitorConfigurationType,
                    MonitorSourceType = config.EffectiveMonitorSourceType,
                    StartTime = DateTime.UtcNow,
                    IsResolved = false,
                    FailureReason = "No ping received",
                };

                if (!await _access.InsertAllowedAsync(MonitorSchemas.MonitorIncident, CreateIncidentCallSite))
                    throw new UnauthorizedAccessException("Creating a monitor incident was denied by the data access policy.");
                await _access.PrepareWriteAsync(MonitorSchemas.MonitorIncident, incident, isInsert: true, CreateIncidentCallSite);
                if (!await InsertUnlessOpenAsync(incident))
                {
                    return; // another check (another replica, or the old service) raised it first
                }

                var update = Builders<MonitorConfiguration>.Update
                    .Set(x => x.CurrentStatus, false)
                    .Set(x => x.LastIncidentAt, DateTime.UtcNow)
                    .Set(x => x.LastCheckedAt, DateTime.UtcNow);

                await UpdateConfigurationAsync(config.ItemId, update, CreateIncidentCallSite);
                await _notificationAlertService.HandleNotificationAlertAsync(config, incident);
                await _emailAlertService.HandleEmailAlertAsync(config, incident);
                _logger.LogInformation("Created new DOWN incident for {HealthName} ({Url})", config.Name, config.Url);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating incident for {HealthName}", config.Name);
                return;
            }
            finally
            {
                gate.Release();
            }
        }

        /// <summary>
        /// Inserts the incident unless the monitor already has an open one: an upsert on
        /// <c>{MonitorId, IsResolved: false}</c> whose <c>$setOnInsert</c> is the whole document. True when this call
        /// inserted it. It matches an open incident that already exists, including one the old service inserted after
        /// this call's first look. It is not atomic across processes: there is no unique index (changes here are
        /// additive only, and the old service shares the collection), so two upserts from different processes that run
        /// at the same moment can both insert. Within this service the leader lease (one Monitor.Worker runs the checks)
        /// and the per-monitor gate above keep creates from racing; the old monitor service must be scaled to 0 (or its
        /// health loop turned off) before switch-over, see docs/devops-handoff.md.
        /// </summary>
        private async Task<bool> InsertUnlessOpenAsync(MonitorIncident incident)
        {
            var classMap = BsonClassMap.LookupClassMap(typeof(MonitorIncident));
            var monitorIdElement = classMap.GetMemberMap(nameof(MonitorIncident.MonitorId)).ElementName;
            var isResolvedElement = classMap.GetMemberMap(nameof(MonitorIncident.IsResolved)).ElementName;

            var document = incident.ToBsonDocument();
            // Equality fields of the filter are written by the upsert itself; repeating them in $setOnInsert conflicts.
            document.Remove(monitorIdElement);
            document.Remove(isResolvedElement);

            // Plain equalities, so the upsert writes both fields into the new document.
            var filter = Builders<MonitorIncident>.Filter.Eq(x => x.MonitorId, incident.MonitorId)
                & Builders<MonitorIncident>.Filter.Eq(x => x.IsResolved, false);
            var update = new BsonDocumentUpdateDefinition<MonitorIncident>(new BsonDocument("$setOnInsert", document));
            var before = await _incidentCollection.FindOneAndUpdateAsync(filter, update,
                new FindOneAndUpdateOptions<MonitorIncident> { IsUpsert = true, ReturnDocument = ReturnDocument.Before });
            return before is null;
        }

        /// <summary>
        /// Marks the monitored service as UP, resolving any open incidents.
        /// </summary>
        public async Task ResolveIncidentAsync(MonitorConfiguration config)
        {
            if (config == null)
            {
                _logger.LogWarning("Null MonitorConfiguration provided to ResolveIncidentAsync");
                return;
            }

            try
            {
                _logger.LogInformation("Checking for unresolved incident for {HealthName}", config.Name);

                var openIncident = await FindOpenIncidentAsync(config.ItemId, "HealthIncidentService.ResolveIncidentAsync");
                var resolvedAt = DateTime.UtcNow;

                if (openIncident == null)
                {
                    _logger.LogInformation("No unresolved incident found for {HealthName}", config.Name);
                }
                else
                {
                    var updateIncident = Builders<MonitorIncident>.Update
                        .Set(x => x.IsResolved, true)
                        .Set(x => x.EndTime, resolvedAt);

                    openIncident.IsResolved = true;
                    openIncident.EndTime = resolvedAt;

                    var incidentFilter = await _access.EditFilterAsync(MonitorSchemas.MonitorIncident,
                        Builders<MonitorIncident>.Filter.Eq(x => x.ItemId, openIncident.ItemId), "HealthIncidentService.ResolveIncidentAsync");
                    if (incidentFilter is not null)
                        await _incidentCollection.UpdateOneAsync(incidentFilter, updateIncident);
                    await _notificationAlertService.HandleNotificationAlertAsync(config, openIncident);
                    await _emailAlertService.HandleEmailAlertAsync(config, openIncident);
                    _logger.LogInformation("Resolved incident for {HealthName} ({Url})", config.Name, config.Url);
                }

                // Always mark config as UP
                var updateHealth = Builders<MonitorConfiguration>.Update
                    .Set(x => x.CurrentStatus, true)
                    .Set(x => x.LastCheckedAt, resolvedAt);

                // LastIncidentAt is the last up/down change: the UI's "Currently up for" counts from it.
                // HTTP monitors already move it on recovery (MonitorIncidentService); heartbeats did not,
                // so their uptime started at the outage instead of the recovery.
                if (openIncident != null)
                    updateHealth = updateHealth.Set(x => x.LastIncidentAt, resolvedAt);

                await UpdateConfigurationAsync(config.ItemId, updateHealth, "HealthIncidentService.ResolveIncidentAsync");

            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error resolving incident for {HealthName}", config.Name);
                throw;
            }
        }

        private async Task<MonitorIncident?> FindOpenIncidentAsync(string monitorId, string callSite)
        {
            var scope = await _access.ReadAsync(MonitorSchemas.MonitorIncident,
                Builders<MonitorIncident>.Filter.Where(x => x.MonitorId == monitorId && !x.IsResolved), callSite);
            return scope.Granted ? await scope.Apply(_incidentCollection).FirstOrDefaultAsync() : null;
        }

        /// <summary>A <c>$set</c> on the configuration's status fields, behind the edit gate and its rules.</summary>
        private async Task UpdateConfigurationAsync(string configId, UpdateDefinition<MonitorConfiguration> update, string callSite)
        {
            var filter = await _access.EditFilterAsync(MonitorSchemas.MonitorConfiguration,
                Builders<MonitorConfiguration>.Filter.Eq(x => x.ItemId, configId), callSite);
            if (filter is null) return;
            await _access.CheckUpdateAsync(MonitorSchemas.MonitorConfiguration, update, callSite);
            await _healthConfigCollection.UpdateOneAsync(filter, update);
        }
    }
}
