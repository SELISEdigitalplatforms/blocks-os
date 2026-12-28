using Blocks.Genesis;
using Identifier.DomainService.Access.History;
using Identifier.DomainService.Entities;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using Microsoft.AspNetCore.Http;
using Blocks.Notifications;
using Blocks.DataAccess.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Identifier.DomainService.Access.Services
{
    public partial class ProjectAccessService : IProjectAccessService
    {
        private readonly IProjectRepository _projectRepository;
        private readonly IPeopleRepository _peopleRepository;
        private readonly IKeyValueStore _store;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly IBuiltInNotificationSender? _notificationSender;
        private readonly ITenants? _tenants;
        private readonly MemberAccessSettings? _memberAccessSettings;
        private readonly IProjectAccessHistory? _accessHistory;
        private readonly ILogger _logger;

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "DI constructor: each parameter is an injected dependency.")]
        public ProjectAccessService(IProjectRepository projectRepository,
                                    IPeopleRepository peopleRepository,
                                    IKeyValueStore store,
                                    IHttpContextAccessor httpContextAccessor,
                                    IBuiltInNotificationSender? notificationSender = null,
                                    ITenants? tenants = null,
                                    MemberAccessSettings? memberAccessSettings = null,
                                    ILogger<ProjectAccessService>? logger = null,
                                    IProjectAccessHistory? accessHistory = null)
        {
            _accessHistory = accessHistory;
            _projectRepository = projectRepository;
            _peopleRepository = peopleRepository;
            _store = store;
            _httpContextAccessor = httpContextAccessor;
            _notificationSender = notificationSender;
            _tenants = tenants;
            _memberAccessSettings = memberAccessSettings;
            _logger = logger ?? (ILogger)NullLogger.Instance;
        }

        /// <summary>
        /// The member access check is <c>Off</c> (Genesis's default, also when no settings are registered): nothing is
        /// checked per environment, so everyone holds everything there, as before.
        /// </summary>
        private bool MemberAccessIsOff => (_memberAccessSettings?.Mode ?? MemberAccessMode.Off) == MemberAccessMode.Off;

        // ── Resolution ──────────────────────────────────────────────────────────

        public async Task<ProjectAccessContext> ResolveAsync(string projectGroupId, CancellationToken cancellationToken = default)
        {
            var items = _httpContextAccessor.HttpContext?.Items;
            var cacheKey = $"{ProjectAccessContext.HttpItemsKey}::{projectGroupId}";

            if (items is not null && items.TryGetValue(cacheKey, out var cached) && cached is ProjectAccessContext hit)
            {
                return hit;
            }

            var userId = BlocksContext.GetContext()?.UserId ?? string.Empty;
            var tenantIds = string.IsNullOrWhiteSpace(projectGroupId)
                ? []
                : await _projectRepository.GetProjectIdsByGroupId(projectGroupId);

            var rows = tenantIds.Count == 0 || string.IsNullOrWhiteSpace(userId)
                ? []
                : await _peopleRepository.GetProjectPeoplesAsync(userId, tenantIds);

            var catalog = await GetCatalogAsync(cancellationToken).ConfigureAwait(false);
            var isOwner = rows.Exists(row => row.IsCreator);

            var context = new ProjectAccessContext
            {
                ProjectGroupId = projectGroupId,
                TenantIds = tenantIds,
                IsMember = rows.Count > 0,
                UserId = userId,
                RowCount = rows.Count,
                OwnerRowCount = rows.Count(row => row.IsCreator),
                // Owner means holding an IsCreator row anywhere in the group — the semantics
                // this has always had. Two stricter rules were tried and both were wrong: "on
                // every tenant" locks out genuine owners, because GetProjectIdsByGroupId counts
                // disabled projects while disabling one deletes its ProjectPeoples rows; and
                // anchoring on the first environment stakes everything on one row surviving.
                //
                // Nothing is lost by being forgiving here, because the escalation is closed
                // where it happens rather than here: only two paths write IsCreator, and both
                // are shut. TransferOwnership is [ProjectPolicy(OwnerOnly)], and provisioning an
                // environment attributes the row to the group's existing owner instead of to
                // whoever triggered it.
                IsOwner = isOwner,
                // The owner holds the whole catalog, not the (usually empty) grants on their own
                // rows. Grants exist to give a contributor a subset of what the owner can do, so
                // there is never anything to write onto an owner's row — SaveAccessPolicy
                // refuses to — and reading their Policies literally answers "the owner may do
                // nothing". The filter short-circuits on IsOwner before it looks here, so this
                // is what keeps every *other* reader of a resolved context agreeing with it.
                Policies = isOwner
                    ? ProjectAccessCatalog.Flatten(catalog).ToHashSet(StringComparer.Ordinal)
                    : Intersect(Union(rows), catalog),
            };

            if (items is not null) items[cacheKey] = context;
            return context;
        }

        /// <summary>
        /// The group a single project belongs to, given either its item id or its tenant id
        /// (a "project key"). One method rather than one per id kind: the caller cannot always
        /// tell which it holds, and trying both is a miss on a document either way.
        /// </summary>
        public async Task<string?> ResolveGroupOfProjectAsync(string projectRef)
        {
            if (string.IsNullOrWhiteSpace(projectRef)) return null;

            var project = await _projectRepository.GetByTenantIdAsync(projectRef)
                       ?? await _projectRepository.GetByIdAsync(projectRef);

            return string.IsNullOrWhiteSpace(project?.TenantGroupId) ? null : project.TenantGroupId;
        }

        // ── Catalog ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Reads the grantable catalog from the key-value store. Read-only: the document is seed
        /// data maintained outside the application, and anything writing it back would race an
        /// operator's edit.
        /// </summary>
        /// <remarks>
        /// <c>impersonated: false</c> reads the root database, where <c>ProjectPeoples</c> also
        /// lives. The default (<c>true</c>) would read whichever tenant the caller happens to be
        /// in, which is not where the document is.
        ///
        /// Cached for the request alongside the access context — it is consulted several times
        /// per call (resolve, then render, then validate) and never changes mid-request.
        /// </remarks>
        public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetCatalogAsync(CancellationToken cancellationToken = default)
        {
            var items = _httpContextAccessor.HttpContext?.Items;

            if (items is not null && items.TryGetValue(CatalogCacheKey, out var cached)
                && cached is IReadOnlyDictionary<string, IReadOnlyList<string>> hit)
            {
                return hit;
            }

            var stored = await _store
                .GetAsync<Dictionary<string, List<string>>>(ProjectAccessCatalog.StoreKey, impersonated: false, cancellationToken)
                .ConfigureAwait(false);

            var catalog = stored is { Count: > 0 }
                ? stored.ToDictionary(entry => entry.Key, entry => (IReadOnlyList<string>)entry.Value)
                : ProjectAccessCatalog.Empty;

            if (items is not null) items[CatalogCacheKey] = catalog;
            return catalog;
        }

        private const string CatalogCacheKey = "blocks-os::project-access-catalog";


        public async Task<IReadOnlyList<string>> FindUnknownPoliciesAsync(IEnumerable<string> declaredPolicies, CancellationToken cancellationToken = default)
        {
            var catalog = await GetCatalogAsync(cancellationToken).ConfigureAwait(false);
            var known = ProjectAccessCatalog.Flatten(catalog).ToHashSet(StringComparer.Ordinal);

            return declaredPolicies
                .Where(policy => !string.IsNullOrWhiteSpace(policy) && !known.Contains(policy))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        // ── Reads ───────────────────────────────────────────────────────────────

        public async Task<GetMyAccessResponse> GetMyAccessAsync(string projectGroupId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(projectGroupId))
            {
                return Invalid<GetMyAccessResponse>("project_group_required", "ProjectGroupId is required.");
            }

            var context = await ResolveAsync(projectGroupId, cancellationToken).ConfigureAwait(false);
            var catalog = await GetCatalogAsync(cancellationToken).ConfigureAwait(false);
            var rows = context.TenantIds.Count == 0 ? [] : await CallerRowsAsync(context);

            return new GetMyAccessResponse
            {
                IsSuccess = true,
                IsOwner = context.IsOwner,
                Role = context.IsOwner ? ProjectRoles.Owner : ProjectRoles.Contributor,
                // Owners already carry the whole catalog out of ResolveAsync.
                Menus = ToMenuGrants(context.Policies, catalog),
                Environments = await MemberEnvironmentsAsync(rows),
                EnvironmentAccess = EnvironmentAccessOf(rows, MemberAccessIsOff),
                OwnerName = context.TenantIds.Count == 0 ? null : await OwnerNameAsync(context),
            };
        }

        public async Task<List<string>> GetPoliciesForSeedingAsync(string projectGroupId, string userId)
        {
            if (string.IsNullOrWhiteSpace(projectGroupId) || string.IsNullOrWhiteSpace(userId)) return [];

            var tenantIds = await _projectRepository.GetProjectIdsByGroupId(projectGroupId);
            if (tenantIds.Count == 0) return [];

            var rows = await _peopleRepository.GetProjectPeoplesAsync(userId, tenantIds);
            return [.. Union(rows)];
        }

        // ── Write ───────────────────────────────────────────────────────────────

        public async Task<SaveAccessPolicyResponse> SaveAccessPolicyAsync(SaveAccessPolicyRequest request, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(request.ProjectGroupId) || string.IsNullOrWhiteSpace(request.UserId))
            {
                return Invalid<SaveAccessPolicyResponse>("property_missing", "ProjectGroupId and UserId are required.");
            }

            var tenantIds = await _projectRepository.GetProjectIdsByGroupId(request.ProjectGroupId);
            if (tenantIds.Count == 0)
            {
                return Invalid<SaveAccessPolicyResponse>("invalid_group_id", "The given groupId is invalid.");
            }

            var (rows, targetError) = await ValidateGrantTargetAsync(request.UserId, tenantIds);
            if (targetError is not null)
            {
                return new SaveAccessPolicyResponse { IsSuccess = false, Errors = targetError };
            }

            var catalog = await GetCatalogAsync(cancellationToken).ConfigureAwait(false);
            var known = ProjectAccessCatalog.Flatten(catalog).ToHashSet(StringComparer.Ordinal);

            var (submitted, unknown) = NormalizeGrants(request.AccessPolicies, known.Contains);
            if (unknown.Count > 0)
            {
                return Invalid<SaveAccessPolicyResponse>("unknown_policy", $"Not in the catalog: {string.Join(", ", unknown)}");
            }

            // Every row of that member in the group, in one write. Grants are group-wide while
            // the membership rows are per-environment, so a single-row write would leave the
            // rows disagreeing with each other.
            await _peopleRepository.UpdateAccessPoliciesAsync([.. rows.Select(row => row.ItemId)], submitted);
            await RecordAccessChangeAsync(request.ProjectGroupId, request.UserId, rows, submitted, []);

            await NotifyAccessChangedAsync(request.ProjectGroupId, request.UserId, cancellationToken);

            return new SaveAccessPolicyResponse { IsSuccess = true, AccessPolicies = submitted };
        }

        // ── Helpers ─────────────────────────────────────────────────────────────

        /// <summary>
        /// The member's rows in the group, or why grants may not be written for them: not a
        /// member, an owner (holds everything already), or a deactivated account.
        /// </summary>
        private async Task<(List<ProjectPeople> rows, Dictionary<string, string>? errors)> ValidateGrantTargetAsync(string userId, List<string> tenantIds)
        {
            var rows = await _peopleRepository.GetProjectPeoplesAsync(userId, tenantIds);
            if (rows.Count == 0)
            {
                return (rows, Error("not_a_member", "That person is not a member of this project."));
            }

            // An owner already holds everything implicitly; writing grants onto their rows would
            // create a second, divergent answer to "what may they do".
            if (rows.Count(row => row.IsCreator) == tenantIds.Count)
            {
                return (rows, Error("owner_has_full_access", "Owners already have every menu; there is nothing to grant."));
            }

            // A deactivated account's access is frozen until an administrator turns it back on.
            var user = await _peopleRepository.GetUserByIdAsync(userId);
            if (UserAccountStatus.IsDeactivated(user))
            {
                return (rows, Error(UserAccountStatus.InactiveErrorCode, UserAccountStatus.InactiveMessage(user.Email)));
            }

            return (rows, null);
        }

        /// <summary>
        /// Trims, removes blanks and duplicates, and sorts submitted grants; adds a feature's <c>view</c> when another
        /// operation of it is present and <c>view</c> is known. Returns the values <paramref name="isKnown"/> refuses
        /// separately; the normalized list is only meaningful when there are none.
        /// </summary>
        /// <remarks>
        /// "view" is implied by any other action on the same menu. Applied on the way in as well as on the way out, so
        /// a grant that reaches the database is never one the reader has to repair.
        /// </remarks>
        private static (List<string> normalized, List<string> unknown) NormalizeGrants(IEnumerable<string?>? values, Func<string, bool> isKnown)
        {
            var submitted = (values ?? [])
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var unknown = submitted.Where(value => !isKnown(value)).ToList();
            if (unknown.Count > 0)
            {
                return (submitted, unknown);
            }

            foreach (var menu in submitted
                         .Select(policy => ProjectAccessCatalog.TryParse(policy, out var m, out var a) && a != ProjectAccessCatalog.ViewAction ? m : null)
                         .Where(menu => menu is not null)
                         .Distinct(StringComparer.Ordinal)
                         .ToList())
            {
                var view = ProjectAccessCatalog.Policy(menu!, ProjectAccessCatalog.ViewAction);
                if (isKnown(view) && !submitted.Contains(view, StringComparer.Ordinal))
                {
                    submitted.Add(view);
                }
            }

            submitted.Sort(StringComparer.Ordinal);
            return (submitted, unknown);
        }

        /// <summary>The caller's rows in the group, read from the root database whatever session the call carries.</summary>
        private async Task<List<ProjectPeople>> CallerRowsAsync(ProjectAccessContext context)
        {
            var userId = BlocksContext.GetContext()?.UserId ?? string.Empty;
            return string.IsNullOrWhiteSpace(userId)
                ? []
                : await _peopleRepository.GetProjectPeoplesAsync(userId, context.TenantIds);
        }

        /// <summary>
        /// Per environment where the caller is an accepted member (creator or confirmed invitation): <c>["*"]</c> for an
        /// owner or a grant of <c>*</c>, otherwise the union of that environment's grants. Every value is <c>["*"]</c>
        /// while the member access check is off.
        /// </summary>
        private static Dictionary<string, List<string>> EnvironmentAccessOf(List<ProjectPeople> rows, bool memberAccessIsOff)
        {
            var access = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var environment in rows
                         .Where(row => (row.IsCreator || row.IsInvitationConfirmed) && !string.IsNullOrWhiteSpace(row.TenantId))
                         .GroupBy(row => row.TenantId, StringComparer.Ordinal))
            {
                var grants = environment
                    .SelectMany(row => row.FeatureGrants ?? [])
                    .Where(grant => !string.IsNullOrWhiteSpace(grant))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(grant => grant, StringComparer.Ordinal)
                    .ToList();

                var full = memberAccessIsOff || environment.Any(row => row.IsCreator) || grants.Contains(AllOperations);
                access[environment.Key] = full ? [AllOperations] : grants;
            }

            return access;
        }

        /// <summary>
        /// The display name of the group's owner, read by id from the root database (the owner's row, then the user), so
        /// a root session and an environment session get the same answer. <c>null</c> when it cannot be found.
        /// </summary>
        private async Task<string?> OwnerNameAsync(ProjectAccessContext context)
        {
            try
            {
                var ownerId = context.IsOwner && !string.IsNullOrWhiteSpace(context.UserId)
                    ? context.UserId
                    : await _peopleRepository.GetOwnerUserIdAsync(context.TenantIds);
                if (string.IsNullOrWhiteSpace(ownerId)) return null;

                var owner = await _peopleRepository.GetRootUserByIdAsync(ownerId);
                var name = string.Join(" ", new[] { owner?.FirstName, owner?.LastName }
                    .Where(part => !string.IsNullOrWhiteSpace(part))
                    .Select(part => part!.Trim()));
                return name.Length == 0 ? null : name;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The name is for display only; a failed look-up must not take the caller's access answer with it.
                _logger.LogWarning(ex, "The owner name of project group {ProjectGroupId} could not be read", context.ProjectGroupId);
                return null;
            }
        }

        private async Task<List<string>> MemberEnvironmentsAsync(List<ProjectPeople> rows)
        {
            var environments = new List<string>();
            foreach (var row in rows)
            {
                var project = await _projectRepository.GetByTenantIdAsync(row.TenantId);
                if (!string.IsNullOrWhiteSpace(project?.Environment) && !environments.Contains(project.Environment))
                {
                    environments.Add(project.Environment);
                }
            }

            return environments;
        }

        private static HashSet<string> Union(IEnumerable<ProjectPeople> rows)
        {
            // Union, not first-row: the rows should agree, and a union means they still behave
            // correctly on the day one of them does not.
            var union = new HashSet<string>(StringComparer.Ordinal);
            var policies = rows
                .Where(row => row.AccessPolicies is not null)
                .SelectMany(row => row.AccessPolicies)
                .Where(policy => !string.IsNullOrWhiteSpace(policy));
            foreach (var policy in policies)
            {
                union.Add(policy.Trim());
            }
            return union;
        }

        private static HashSet<string> Intersect(HashSet<string> policies, IReadOnlyDictionary<string, IReadOnlyList<string>> catalog)
        {
            // The stored list is hand-editable, so a retired or mistyped entry can reach a read.
            // Intersecting means the sidebar can never show a menu the server then refuses.
            var known = ProjectAccessCatalog.Flatten(catalog).ToHashSet(StringComparer.Ordinal);
            var kept = new HashSet<string>(policies.Where(known.Contains), StringComparer.Ordinal);

            foreach (var menu in kept
                         .Select(policy => ProjectAccessCatalog.TryParse(policy, out var m, out _) ? m : null)
                         .Where(menu => menu is not null)
                         .Distinct(StringComparer.Ordinal)
                         .ToList())
            {
                var view = ProjectAccessCatalog.Policy(menu!, ProjectAccessCatalog.ViewAction);
                if (known.Contains(view)) kept.Add(view);
            }

            return kept;
        }

        private static List<MenuGrant> ToMenuGrants(HashSet<string> policies, IReadOnlyDictionary<string, IReadOnlyList<string>> catalog)
        {
            return catalog
                .Select(entry => new MenuGrant
                {
                    MenuId = entry.Key,
                    Actions = [.. entry.Value.Where(action => policies.Contains(ProjectAccessCatalog.Policy(entry.Key, action)))],
                })
                .Where(grant => grant.Actions.Count > 0)
                .ToList();
        }

        private static T Invalid<T>(string code, string message) where T : Blocks.Genesis.BaseResponse, new()
        {
            return new T { IsSuccess = false, Errors = Error(code, message) };
        }

        private static Dictionary<string, string> Error(string code, string message) => new() { { code, message } };
    }
}
