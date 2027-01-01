using Blocks.DataAccess.Notifications;
using Blocks.Genesis;
using Blocks.Notifications;
using Identifier.DomainService.People;
using Identifier.DomainService.Shared.Utilities;
using Microsoft.Extensions.Logging;

namespace Identifier.DomainService.Access.Services
{
    /// <summary>
    /// Environment grants: what an owner can grant per environment (the list documents of every service) and the save
    /// call that writes a person's grants.
    /// </summary>
    /// <remarks>
    /// The list of menus, actions and endpoints lives in the root key-value store only, one document per service under
    /// <c>project-feature-guards:{service}</c> (Genesis <see cref="ProjectFeatureGuards"/>). Nothing here writes them.
    /// The endpoints in them are for the Genesis member access check and are never returned.
    /// </remarks>
    public partial class ProjectAccessService
    {
        /// <summary>The grant that stands for every operation in an environment, including menus added later.</summary>
        public const string AllOperations = MemberAccess.AllOperations;

        private const string FeatureGuardsCacheKey = "blocks-os::project-feature-guards";

        public async Task<GetProjectFeaturesResponse> GetFeaturesAsync(string? projectGroupId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(projectGroupId))
            {
                return Invalid<GetProjectFeaturesResponse>("property_missing", "ProjectGroupId is required.");
            }

            var context = await ResolveAsync(projectGroupId, cancellationToken).ConfigureAwait(false);
            if (context.TenantIds.Count == 0)
            {
                return Invalid<GetProjectFeaturesResponse>("invalid_group_id", "The given groupId is invalid.");
            }

            // An installation that does not check environment grants offers none to set.
            if (MemberAccessIsOff)
            {
                return new GetProjectFeaturesResponse { IsSuccess = true };
            }

            var withRootOnly = ContainsRootProject(context.TenantIds);
            var features = (await GetFeatureGuardsAsync(cancellationToken).ConfigureAwait(false))
                .Where(feature => withRootOnly || feature.RootOnly != true)
                .Select(ToItem)
                .ToList();

            return new GetProjectFeaturesResponse { IsSuccess = true, Features = features };
        }

        public async Task<SaveProjectAccessResponse> SaveProjectAccessAsync(SaveProjectAccessRequest request, CancellationToken cancellationToken = default)
        {
            if (request is null || string.IsNullOrWhiteSpace(request.ProjectGroupId) || string.IsNullOrWhiteSpace(request.UserId)
                || (request.Project is null && request.Environments is null))
            {
                return Invalid<SaveProjectAccessResponse>("property_missing", "ProjectGroupId, UserId and project or environments are required.");
            }

            var context = await ResolveAsync(request.ProjectGroupId, cancellationToken).ConfigureAwait(false);
            var tenantIds = context.TenantIds;
            if (tenantIds.Count == 0)
            {
                return Invalid<SaveProjectAccessResponse>("invalid_group_id", "The given groupId is invalid.");
            }

            var (rows, targetError) = await ValidateGrantTargetAsync(request.UserId, tenantIds);
            if (targetError is not null)
            {
                return new SaveProjectAccessResponse { IsSuccess = false, Errors = targetError };
            }

            // An environment named with a null list is treated as left out.
            var named = (request.Environments ?? [])
                .Where(entry => entry.Value is not null)
                .ToDictionary(entry => entry.Key, entry => entry.Value!, StringComparer.Ordinal);

            var environmentError = CheckNamedEnvironments(named.Keys, rows, tenantIds);
            if (environmentError is not null)
            {
                return new SaveProjectAccessResponse { IsSuccess = false, Errors = environmentError };
            }

            List<string>? project = null;
            if (request.Project is not null)
            {
                var known = ProjectAccessCatalog.Flatten(await GetCatalogAsync(cancellationToken).ConfigureAwait(false))
                    .ToHashSet(StringComparer.Ordinal);
                var (normalized, unknown) = NormalizeGrants(request.Project, known.Contains);
                if (unknown.Count > 0)
                {
                    return Invalid<SaveProjectAccessResponse>("unknown_policy", $"Not in the catalog: {string.Join(", ", unknown)}");
                }

                project = normalized;
            }

            var grants = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (named.Count > 0)
            {
                var grantable = GrantableOperations(await GetFeatureGuardsAsync(cancellationToken).ConfigureAwait(false), ContainsRootProject(tenantIds));
                var unknown = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var (tenantId, values) in named)
                {
                    var (normalized, refused) = NormalizeEnvironmentGrants(values, grantable);
                    unknown.UnionWith(refused);
                    grants[tenantId] = normalized;
                }

                if (unknown.Count > 0)
                {
                    return Invalid<SaveProjectAccessResponse>("unknown_operation", string.Join(", ", unknown));
                }
            }

            // Everything is checked; one bulk write for every row of the person that changes.
            var changed = rows.Exists(row => Changes(row, project, grants));
            await _peopleRepository.SaveGrantsAsync([.. rows
                .Where(row => project is not null || grants.ContainsKey(row.TenantId))
                .Select(row => new ProjectPeopleGrantUpdate(row.ItemId, project, grants.GetValueOrDefault(row.TenantId)))]);

            // After the change and before anything that honours the request's cancellation (C5).
            await RecordAccessChangeAsync(request.ProjectGroupId, request.UserId, rows, project, grants);

            if (changed)
            {
                await NotifyAccessChangedAsync(request.ProjectGroupId, request.UserId, cancellationToken);
                _logger.LogInformation(
                    "Project access changed by {ChangedBy} for {UserId} in project group {ProjectGroupId}: environments [{Environments}], project pages {ProjectPagesChanged}",
                    BlocksContext.GetContext()?.UserId, LogValue.Clean(request.UserId), LogValue.Clean(request.ProjectGroupId),
                    LogValue.Clean(string.Join(", ", grants.Keys)), project is not null);
            }

            return new SaveProjectAccessResponse { IsSuccess = true, Project = project, Environments = grants };
        }

        /// <summary>
        /// A named environment must not be one the person owns, and must be in the project with a row of the person
        /// (accepted or not).
        /// </summary>
        private static Dictionary<string, string>? CheckNamedEnvironments(IEnumerable<string> named, List<Entities.ProjectPeople> rows, List<string> tenantIds)
        {
            var names = named.ToList();
            var owned = names.Where(tenantId => rows.Exists(row => row.TenantId == tenantId && row.IsCreator)).ToList();
            if (owned.Count > 0)
            {
                return Error("owner_has_full_access", $"The owner already has full access in: {string.Join(", ", owned)}");
            }

            var notShared = names.Where(tenantId => !tenantIds.Contains(tenantId) || !rows.Exists(row => row.TenantId == tenantId)).ToList();
            return notShared.Count > 0
                ? Error("environment_not_shared", $"Not an environment of this project shared with this person: {string.Join(", ", notShared)}")
                : null;
        }

        /// <summary>
        /// Normalizes one environment's grants: known values only (<c>*</c> always), a list holding <c>*</c> becomes
        /// <c>["*"]</c>, and a feature's <c>view</c> is added next to its other operations.
        /// </summary>
        private static (List<string> normalized, List<string> unknown) NormalizeEnvironmentGrants(
            IEnumerable<string?> values, IReadOnlyDictionary<string, HashSet<string>> grantable)
        {
            var (normalized, unknown) = NormalizeGrants(values, value => value == AllOperations || IsGrantable(value, grantable));
            if (unknown.Count == 0 && normalized.Contains(AllOperations))
            {
                return ([AllOperations], unknown);
            }

            return (normalized, unknown);
        }

        private static bool IsGrantable(string value, IReadOnlyDictionary<string, HashSet<string>> grantable) =>
            ProjectAccessCatalog.TryParse(value, out var feature, out var operation)
            && value == ProjectAccessCatalog.Policy(feature, operation)
            && grantable.TryGetValue(feature, out var operations)
            && operations.Contains(operation);

        /// <summary>Feature id to its operation ids, without root-only features unless the project is the root project.</summary>
        private static Dictionary<string, HashSet<string>> GrantableOperations(IReadOnlyList<ProjectFeature> features, bool withRootOnly) =>
            features
                .Where(feature => withRootOnly || feature.RootOnly != true)
                .ToDictionary(
                    feature => feature.Id,
                    feature => (feature.Operations ?? [])
                        .Where(operation => operation is not null && !string.IsNullOrWhiteSpace(operation.Id))
                        .Select(operation => operation.Id)
                        .ToHashSet(StringComparer.Ordinal),
                    StringComparer.Ordinal);

        private static bool Changes(Entities.ProjectPeople row, List<string>? project, Dictionary<string, List<string>> grants) =>
            (project is not null && !(row.AccessPolicies ?? []).SequenceEqual(project, StringComparer.Ordinal))
            || (grants.TryGetValue(row.TenantId, out var environment)
                && (row.FeatureGrants is null || !row.FeatureGrants.SequenceEqual(environment, StringComparer.Ordinal)));

        private async Task NotifyAccessChangedAsync(string projectGroupId, string userId, CancellationToken cancellationToken)
        {
            if (_notificationSender is null) return;

            await _notificationSender.SendAsync(new BuiltInNotification
            {
                ConfigurationName = BuiltInNotificationNames.ProjectAccessChanged,
                Event = "project-access-changed",
                Title = "Your project access changed",
                Description = "What you can see and do in a project was updated.",
                Ids = new Dictionary<string, string?>
                {
                    ["projectGroupId"] = projectGroupId,
                    ["userId"] = userId
                },
                UserIds = [userId]
            }, cancellationToken);
        }

        /// <summary>Whether any environment of the group is the root project (root-only features are offered there only).</summary>
        private bool ContainsRootProject(List<string> tenantIds) =>
            _tenants is not null && tenantIds.Exists(tenantId => _tenants.GetTenantByID(tenantId) is { IsRootTenant: true });

        /// <summary>
        /// The features of every list document in the root key-value store, merged and sorted by order, then id. The same
        /// feature id in two documents: the first by key wins and one warning is logged. Missing or unreadable documents
        /// give an empty list, which leaves only <c>*</c> and <c>[]</c> grantable. Read once per request.
        /// </summary>
        private async Task<IReadOnlyList<ProjectFeature>> GetFeatureGuardsAsync(CancellationToken cancellationToken)
        {
            var items = _httpContextAccessor.HttpContext?.Items;
            if (items is not null && items.TryGetValue(FeatureGuardsCacheKey, out var cached) && cached is IReadOnlyList<ProjectFeature> hit)
            {
                return hit;
            }

            IReadOnlyList<ProjectFeatureGuards> documents;
            try
            {
                documents = await _store
                    .GetByPrefixAsync<ProjectFeatureGuards>(ProjectFeatureGuards.KeyPrefix, impersonated: false, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The project feature list documents could not be read; no environment grant is offered");
                documents = [];
            }

            var merged = new Dictionary<string, (ProjectFeature Feature, string? Service)>(StringComparer.Ordinal);
            // A document without a service name sorts as the bare prefix, so before every named one.
            var listed = (documents ?? [])
                .Where(document => document is not null)
                .OrderBy(document => ProjectFeatureGuards.Key(document.Service ?? string.Empty), StringComparer.Ordinal)
                .SelectMany(document => (document.Features ?? [])
                    .Where(feature => feature is not null && !string.IsNullOrWhiteSpace(feature.Id))
                    .Select(feature => (Feature: feature, document.Service)));
            foreach (var (feature, service) in listed)
            {
                if (merged.TryAdd(feature.Id, (feature, service)))
                {
                    continue;
                }

                _logger.LogWarning("Project feature {FeatureId} is in more than one list document; the one of {KeptService} is used, not the one of {IgnoredService}",
                    feature.Id, merged[feature.Id].Service, service);
            }

            IReadOnlyList<ProjectFeature> features = [.. merged.Values
                .Select(entry => entry.Feature)
                .OrderBy(feature => feature.Order ?? int.MaxValue)
                .ThenBy(feature => feature.Id, StringComparer.Ordinal)];

            if (items is not null) items[FeatureGuardsCacheKey] = features;
            return features;
        }

        private static ProjectFeatureItem ToItem(ProjectFeature feature) => new()
        {
            Id = feature.Id,
            Label = feature.Label,
            Group = feature.Group,
            Order = feature.Order,
            Note = feature.Note,
            RootOnly = feature.RootOnly == true,
            Operations = [.. (feature.Operations ?? [])
                .Where(operation => operation is not null && !string.IsNullOrWhiteSpace(operation.Id))
                .Select(operation => new ProjectFeatureOperationItem { Id = operation.Id, Label = operation.Label, Warn = operation.Warn })],
        };
    }
}
