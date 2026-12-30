using Blocks.Genesis;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>Data access of <see cref="FunctionAppTenantEntity"/> (root database).</summary>
    public interface IFunctionAppTenantRepository
    {
        Task<FunctionAppTenantEntity?> GetAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Applies the given settings (null = unchanged) and raises the version. With <see cref="FunctionAppSettingsChange.ExpectedVersion"/>
        /// only while the stored version is still that one (0 = no record yet; compare-and-swap); null when another change won.
        /// </summary>
        Task<FunctionAppTenantEntity?> UpdateSettingsAsync(string tenantId, FunctionAppSettingsChange change, string? actor, CancellationToken cancellationToken = default);

        /// <summary>
        /// Replaces ctx.config when the stored version is still <paramref name="expectedVersion"/> (0 = no record yet)
        /// and raises the version; null when another change won (compare-and-swap).
        /// </summary>
        Task<FunctionAppTenantEntity?> ReplaceConfigAsync(string tenantId, Dictionary<string, string> config, long expectedVersion, string? actor, CancellationToken cancellationToken = default);

        /// <summary>Stores the plan and raises the version.</summary>
        Task<FunctionAppTenantEntity> SetPlanAsync(string tenantId, FunctionAppPlan plan, string? actor, CancellationToken cancellationToken = default);

        /// <summary>
        /// Records that deploy <paramref name="deployId"/> (a deploy or a rollback) made <paramref name="commitId"/> live; the
        /// commit live before becomes the previous one. Once per deploy id (a repeat changes nothing), by compare-and-swap on
        /// the live and previous commit. 409 when the record kept changing.
        /// </summary>
        Task<LiveCommitChange> RecordLiveAsync(string tenantId, string deployId, string commitId, string? actor, CancellationToken cancellationToken = default);
    }

    /// <summary>The record after <see cref="IFunctionAppTenantRepository.RecordLiveAsync"/>; <paramref name="Changed"/> false for a repeat.</summary>
    public sealed record LiveCommitChange(FunctionAppTenantEntity Tenant, bool Changed);

    /// <summary>A settings change; null fields stay as they are. <paramref name="ExpectedVersion"/>: the version the change is based on (null = any).</summary>
    public sealed record FunctionAppSettingsChange(
        IReadOnlyDictionary<string, string>? Config = null,
        IReadOnlyList<string>? SecretNames = null,
        IReadOnlyList<string>? PausedFunctions = null,
        bool? WebSocketsEnabled = null,
        bool? WorkflowStepEnabled = null,
        long? ExpectedVersion = null);

    /// <inheritdoc cref="IFunctionAppTenantRepository"/>
    public sealed class FunctionAppTenantRepository : IFunctionAppTenantRepository
    {
        private const int DuplicateKey = 11000;
        /// <summary>Mongo error when a field is set inside a value that is not a document (here: <c>Plan: null</c>).</summary>
        private const int PathNotViable = 28;
        private const int MaxLiveTries = 3;
        private const int MaxLiveDeployIds = 20;
        private readonly IDbContextProvider _db;
        private int _indexed;

        public FunctionAppTenantRepository(IDbContextProvider db)
        {
            _db = db;
        }

        private IMongoCollection<FunctionAppTenantEntity> Collection()
            => _db.GetCollection<FunctionAppTenantEntity>(FunctionAppConstants.TenantsCollection);

        private async Task EnsureIndexesAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _indexed, 1) == 1) return;
            var keys = Builders<FunctionAppTenantEntity>.IndexKeys;
            await Collection().Indexes.CreateOneAsync(
                new CreateIndexModel<FunctionAppTenantEntity>(keys.Ascending(t => t.Namespace), new CreateIndexOptions { Unique = true }),
                cancellationToken: cancellationToken);
        }

        public async Task<FunctionAppTenantEntity?> GetAsync(string tenantId, CancellationToken cancellationToken = default)
            => await Collection().Find(t => t.TenantId == tenantId).FirstOrDefaultAsync(cancellationToken);

        public async Task<FunctionAppTenantEntity?> UpdateSettingsAsync(string tenantId, FunctionAppSettingsChange change, string? actor, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(change);
            var update = Builders<FunctionAppTenantEntity>.Update.Set(t => t.UpdatedBy, actor);
            if (change.Config is not null) update = update.Set(t => t.Config, new Dictionary<string, string>(change.Config, StringComparer.Ordinal));
            if (change.SecretNames is not null) update = update.Set(t => t.SecretNames, [.. change.SecretNames]);
            if (change.PausedFunctions is not null) update = update.Set(t => t.PausedFunctions, [.. change.PausedFunctions]);
            if (change.WebSocketsEnabled is { } webSockets) update = update.Set(t => t.WebSocketsEnabled, webSockets);
            if (change.WorkflowStepEnabled is { } workflowStep) update = update.Set(t => t.WorkflowStepEnabled, workflowStep);
            if (change.ExpectedVersion is not { } expected) return await UpsertAsync(tenantId, update, cancellationToken);
            return await SwapAsync(tenantId, update, expected, cancellationToken);
        }

        /// <summary>The update while the stored version is still <paramref name="expectedVersion"/> (0 = no record yet); null when another change won.</summary>
        private async Task<FunctionAppTenantEntity?> SwapAsync(
            string tenantId, UpdateDefinition<FunctionAppTenantEntity> update, long expectedVersion, CancellationToken cancellationToken)
        {
            await EnsureIndexesAsync(cancellationToken);
            var full = update
                .Inc(t => t.Version, 1)
                .Set(t => t.UpdatedAt, DateTime.UtcNow)
                .SetOnInsert(t => t.Namespace, FunctionAppConstants.NamespaceOf(tenantId));
            var options = new FindOneAndUpdateOptions<FunctionAppTenantEntity> { IsUpsert = expectedVersion == 0, ReturnDocument = ReturnDocument.After };
            try
            {
                var saved = await Collection().FindOneAndUpdateAsync<FunctionAppTenantEntity>(
                    t => t.TenantId == tenantId && t.Version == expectedVersion, full, options, cancellationToken);
                if (saved is not null) await FillMissingAsync(tenantId, cancellationToken);
                return saved;
            }
            catch (MongoCommandException ex) when (ex.Code == DuplicateKey)
            {
                // The record was created meanwhile: the insert of the upsert lost.
                return null;
            }
        }

        public async Task<FunctionAppTenantEntity?> ReplaceConfigAsync(string tenantId, Dictionary<string, string> config, long expectedVersion, string? actor, CancellationToken cancellationToken = default)
        {
            await EnsureIndexesAsync(cancellationToken);
            var update = Builders<FunctionAppTenantEntity>.Update
                .Set(t => t.Config, config)
                .Set(t => t.UpdatedBy, actor)
                .Inc(t => t.Version, 1)
                .Set(t => t.UpdatedAt, DateTime.UtcNow)
                .SetOnInsert(t => t.Namespace, FunctionAppConstants.NamespaceOf(tenantId));
            var options = new FindOneAndUpdateOptions<FunctionAppTenantEntity> { IsUpsert = expectedVersion == 0, ReturnDocument = ReturnDocument.After };
            try
            {
                var saved = await Collection().FindOneAndUpdateAsync<FunctionAppTenantEntity>(
                    t => t.TenantId == tenantId && t.Version == expectedVersion, update, options, cancellationToken);
                if (saved is not null) await FillMissingAsync(tenantId, cancellationToken);
                return saved;
            }
            catch (MongoCommandException ex) when (ex.Code == DuplicateKey)
            {
                // The record was created meanwhile: the insert of the upsert lost.
                return null;
            }
        }

        public async Task<FunctionAppTenantEntity> SetPlanAsync(string tenantId, FunctionAppPlan plan, string? actor, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(plan);
            try
            {
                return await UpsertAsync(tenantId, PlanUpdate(plan, actor), cancellationToken);
            }
            catch (MongoCommandException ex) when (ex.Code == PathNotViable)
            {
                // A record whose Plan is null has no hand-set fields to keep: store the whole plan.
                return await UpsertAsync(tenantId, Builders<FunctionAppTenantEntity>.Update.Set(t => t.Plan, plan).Set(t => t.UpdatedBy, actor), cancellationToken);
            }
        }

        /// <summary>
        /// The plan fields OS owns, set one by one: <c>Plan.Plan</c>, <c>Plan.MaxPods</c> and <c>Plan.Size</c> when given.
        /// Fields set by hand in the database (<c>Plan.Size</c> when none is given, <c>Plan.GraceSeconds</c>,
        /// <c>Plan.Scale</c>) are never touched.
        /// </summary>
        internal static UpdateDefinition<FunctionAppTenantEntity> PlanUpdate(FunctionAppPlan plan, string? actor)
        {
            var update = Builders<FunctionAppTenantEntity>.Update
                .Set(t => t.Plan!.Plan, plan.Plan)
                .Set(t => t.Plan!.MaxPods, plan.MaxPods)
                .Set(t => t.UpdatedBy, actor);
            return plan.Size is null ? update : update.Set(t => t.Plan!.Size, plan.Size);
        }

        public async Task<LiveCommitChange> RecordLiveAsync(string tenantId, string deployId, string commitId, string? actor, CancellationToken cancellationToken = default)
        {
            await EnsureIndexesAsync(cancellationToken);
            for (var attempt = 1; attempt <= MaxLiveTries; attempt++)
            {
                var current = await GetAsync(tenantId, cancellationToken);
                if (current is not null && current.LiveDeployIds.Contains(deployId, StringComparer.Ordinal)) return new LiveCommitChange(current, false);

                var saved = await TryRecordLiveAsync(tenantId, deployId, current, commitId, PreviousAfter(current, commitId), actor, cancellationToken);
                if (saved is not null) return new LiveCommitChange(saved, true);
            }
            throw FunctionAppException.Conflict("The live version changed meanwhile; try again.");
        }

        /// <summary>The previous commit once <paramref name="commitId"/> is live: the one live before, kept when it stays live.</summary>
        internal static string? PreviousAfter(FunctionAppTenantEntity? current, string commitId)
            => current?.DeployedCommitId == commitId ? current.PreviousCommitId : current?.DeployedCommitId;

        private async Task<FunctionAppTenantEntity?> TryRecordLiveAsync(
            string tenantId, string deployId, FunctionAppTenantEntity? current, string live, string? previous, string? actor, CancellationToken cancellationToken)
        {
            var f = Builders<FunctionAppTenantEntity>.Filter;
            var filter = f.Eq(t => t.TenantId, tenantId)
                & f.Eq(t => t.DeployedCommitId, current?.DeployedCommitId)
                & f.Eq(t => t.PreviousCommitId, current?.PreviousCommitId)
                & f.Not(f.AnyEq(t => t.LiveDeployIds, deployId));
            var update = Builders<FunctionAppTenantEntity>.Update
                .Set(t => t.DeployedCommitId, live)
                .Set(t => t.PreviousCommitId, previous)
                .PushEach(t => t.LiveDeployIds, [deployId], slice: -MaxLiveDeployIds)
                .Set(t => t.UpdatedBy, actor)
                .Inc(t => t.Version, 1)
                .Set(t => t.UpdatedAt, DateTime.UtcNow)
                .SetOnInsert(t => t.Namespace, FunctionAppConstants.NamespaceOf(tenantId));
            var options = new FindOneAndUpdateOptions<FunctionAppTenantEntity> { IsUpsert = current is null, ReturnDocument = ReturnDocument.After };
            try
            {
                var saved = await Collection().FindOneAndUpdateAsync(filter, update, options, cancellationToken);
                if (saved is not null) await FillMissingAsync(tenantId, cancellationToken);
                return saved;
            }
            catch (MongoCommandException ex) when (ex.Code == DuplicateKey)
            {
                // The record was created meanwhile: the insert of the upsert lost; read it again.
                return null;
            }
        }

        private async Task<FunctionAppTenantEntity> UpsertAsync(
            string tenantId, UpdateDefinition<FunctionAppTenantEntity> update, CancellationToken cancellationToken)
        {
            await EnsureIndexesAsync(cancellationToken);
            var full = update
                .Inc(t => t.Version, 1)
                .Set(t => t.UpdatedAt, DateTime.UtcNow)
                .SetOnInsert(t => t.Namespace, FunctionAppConstants.NamespaceOf(tenantId));
            var options = new FindOneAndUpdateOptions<FunctionAppTenantEntity> { IsUpsert = true, ReturnDocument = ReturnDocument.After };
            var saved = await Collection().FindOneAndUpdateAsync<FunctionAppTenantEntity>(t => t.TenantId == tenantId, full, options, cancellationToken);
            await FillMissingAsync(tenantId, cancellationToken);
            return saved;
        }

        /// <summary>
        /// After a write: puts the defaults into the fields the record still lacks (see <see cref="FunctionAppTenantDefaults"/>).
        /// The write is already saved, so a failure here is left for the next write to fill again; it never fails the caller.
        /// </summary>
        private async Task FillMissingAsync(string tenantId, CancellationToken cancellationToken)
        {
            try
            {
                await Collection().UpdateOneAsync(t => t.TenantId == tenantId, FunctionAppTenantDefaults.FillMissing(tenantId), cancellationToken: cancellationToken);
            }
            catch (MongoException)
            {
                // Idempotent: the next write fills the same fields.
            }
        }
    }
}
