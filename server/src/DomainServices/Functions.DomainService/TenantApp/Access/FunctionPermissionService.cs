using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis.Entities.Iam;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Access
{
    /// <summary>A function settings file about to be saved: its content before (null = new file) and after.</summary>
    public sealed record FunctionSettingsSave(string TenantId, string UserId, string FunctionId, string? OldContent, string NewContent);

    /// <summary>
    /// Keeps an IAM permission for every <c>access.resource</c> of a private function, in the project's
    /// <c>Permissions</c> collection, one copy per organization (<c>default</c> and each organization; IAM copies
    /// <c>default</c> into organizations created later). Created with no roles; nobody can call until an admin gives a
    /// role or a user the permission.
    /// </summary>
    public interface IFunctionPermissionService
    {
        /// <summary>
        /// On a settings save: creates the missing copies of the new resource (a rename copies the old resource's roles per
        /// organization into the new copies and leaves the old one as it is), and restores an archived one with its roles.
        /// Idempotent; parallel saves never make a second copy.
        /// </summary>
        Task RegisterAsync(FunctionSettingsSave save, CancellationToken cancellationToken = default);

        /// <summary>
        /// After a successful deploy or rollback: makes sure every resource of the live functions has its copies, then
        /// archives (never deletes) function-app permissions no longer named by the live commit, the head or any working
        /// copy. Archived permissions keep their roles.
        /// </summary>
        Task ReconcileAsync(string tenantId, string? actor, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionPermissionService"/>
    public sealed class FunctionPermissionService(
        IFunctionPermissionRepository permissions, IFunctionResourceUsage usage, IFunctionAppAuditWriter audit, ILogger<FunctionPermissionService> logger) : IFunctionPermissionService
    {
        public const string CreatedEvent = "access.permission.created";
        public const string RestoredEvent = "access.permission.restored";
        public const string ArchivedEvent = "access.permission.archived";
        private const string ResourceKey = "resource";

        public async Task RegisterAsync(FunctionSettingsSave save, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(save);
            var resource = WorkspaceAccessRules.ResourceOf(save.NewContent);
            if (resource is null) return;
            var previous = WorkspaceAccessRules.ResourceOf(save.OldContent);
            var renamedFrom = previous is not null && previous != resource ? previous : null;
            try
            {
                var organizations = await permissions.GetOrganizationIdsAsync(save.TenantId, cancellationToken);
                await EnsureAsync(new EnsureRequest(save.TenantId, save.UserId, save.FunctionId, NameOf(save.NewContent, save.FunctionId), resource, renamedFrom), organizations, cancellationToken);
            }
            catch (MongoException ex)
            {
                logger.LogWarning(ex, "The IAM permission of function {FunctionId} could not be saved", save.FunctionId);
                throw FunctionAppException.Unavailable("The IAM permission of this function could not be saved now. Try again.");
            }
        }

        public async Task ReconcileAsync(string tenantId, string? actor, CancellationToken cancellationToken = default)
        {
            // Read the active list before the usage: a resource created by a save after this point is never archived here.
            var active = await permissions.GetActiveResourcesAsync(tenantId, cancellationToken);
            var live = await usage.LiveAsync(tenantId, cancellationToken);
            if (live.Count > 0)
            {
                var organizations = await permissions.GetOrganizationIdsAsync(tenantId, cancellationToken);
                foreach (var (functionId, resource) in live)
                    await EnsureAsync(new EnsureRequest(tenantId, actor, functionId, functionId, resource, null), organizations, cancellationToken);
            }

            var inUse = await usage.InUseAsync(tenantId, cancellationToken);
            var archived = new List<string>();
            foreach (var resource in active.Where(r => !inUse.Contains(r)))
            {
                if (await SetArchivedAsync(tenantId, resource, true, actor, cancellationToken)) archived.Add(resource);
            }
            if (archived.Count == 0) return;

            // A save that named one of them while this ran gets it back with its roles.
            var nowInUse = await usage.InUseAsync(tenantId, cancellationToken);
            foreach (var resource in archived.Where(nowInUse.Contains))
                await SetArchivedAsync(tenantId, resource, false, actor, cancellationToken);
        }

        private sealed record EnsureRequest(string TenantId, string? Actor, string FunctionId, string Name, string Resource, string? RenamedFrom);

        private async Task EnsureAsync(EnsureRequest request, IReadOnlyList<string> organizations, CancellationToken cancellationToken)
        {
            var existing = await permissions.GetByResourceAsync(request.TenantId, request.Resource, cancellationToken);
            if (existing.Any(p => p.IsArchived && p.Tags?.Contains(FunctionAccessCatalog.Tag) == true))
                await SetArchivedAsync(request.TenantId, request.Resource, false, request.Actor, cancellationToken);

            var missing = organizations.Where(o => !existing.Any(p => p.OrganizationId == o)).ToList();
            if (missing.Count == 0) return;
            var oldRoles = await RolesByOrganizationAsync(request.TenantId, request.RenamedFrom, cancellationToken);
            var created = 0;
            foreach (var organizationId in missing)
            {
                var roles = oldRoles.GetValueOrDefault(organizationId) ?? [];
                if (!await permissions.InsertIfMissingAsync(request.TenantId, NewPermission(request, organizationId, roles), cancellationToken)) continue;
                created++;
                foreach (var slug in roles) await permissions.RefreshRoleCountAsync(request.TenantId, slug, organizationId, cancellationToken);
            }
            if (created == 0) return;
            await audit.WriteAsync(request.TenantId, CreatedEvent, request.Actor, new Dictionary<string, string>
            {
                [ResourceKey] = request.Resource,
                ["function"] = request.FunctionId,
                ["organizations"] = created.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["rolesCopiedFrom"] = request.RenamedFrom ?? string.Empty,
            }, cancellationToken);
        }

        private async Task<Dictionary<string, List<string>>> RolesByOrganizationAsync(string tenantId, string? resource, CancellationToken cancellationToken)
        {
            if (resource is null) return [];
            var copies = await permissions.GetByResourceAsync(tenantId, resource, cancellationToken);
            return copies
                .GroupBy(p => p.OrganizationId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.SelectMany(p => p.Roles ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        }

        /// <summary>Archives or restores every copy and recounts the roles they name (IAM's archive does the same). True when anything changed.</summary>
        private async Task<bool> SetArchivedAsync(string tenantId, string resource, bool archived, string? actor, CancellationToken cancellationToken)
        {
            var changed = await permissions.SetArchivedAsync(tenantId, resource, archived, actor, cancellationToken);
            if (changed == 0) return false;
            foreach (var copy in await permissions.GetByResourceAsync(tenantId, resource, cancellationToken))
            {
                foreach (var slug in (copy.Roles ?? []).Distinct(StringComparer.Ordinal))
                    await permissions.RefreshRoleCountAsync(tenantId, slug, copy.OrganizationId, cancellationToken);
            }
            await audit.WriteAsync(tenantId, archived ? ArchivedEvent : RestoredEvent, actor,
                new Dictionary<string, string> { [ResourceKey] = resource, ["copies"] = changed.ToString(System.Globalization.CultureInfo.InvariantCulture) }, cancellationToken);
            return true;
        }

        /// <summary>The document blocks-iam writes for a permission (ProcessCreatePermissionRequestAsync / InsertPermissionForAllOrg).</summary>
        internal static Permission NewPermission(string functionId, string name, string resource, string organizationId, string? actor, List<string> roles)
        {
            var now = DateTime.UtcNow;
            return new Permission
            {
                ItemId = FunctionAccessCatalog.PermissionId(organizationId, resource),
                CreatedDate = now,
                CreatedBy = actor,
                LastUpdatedDate = now,
                LastUpdatedBy = actor,
                Name = name,
                Description = $"Calls the function {name} (from the function app).",
                Type = FunctionAccessCatalog.TypeOf(resource),
                Resource = resource,
                Tags = [FunctionAccessCatalog.Tag, FunctionAccessCatalog.FunctionTag(functionId)],
                IsBuiltIn = false,
                IsArchived = false,
                ResourceGroup = FunctionAccessCatalog.ResourceGroup,
                PermissionSeverity = PermissionSeverity.None,
                DependentPermissions = [],
                OrganizationId = organizationId,
                Roles = roles,
            };
        }

        private static Permission NewPermission(EnsureRequest request, string organizationId, List<string> roles)
            => NewPermission(request.FunctionId, request.Name, request.Resource, organizationId, request.Actor, roles);

        /// <summary>The settings <c>name</c>, else the function id.</summary>
        private static string NameOf(string content, string functionId)
        {
            try
            {
                return JsonNode.Parse(content)?["name"] is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { Length: > 0 } name
                    ? name
                    : functionId;
            }
            catch (JsonException)
            {
                return functionId;
            }
        }
    }
}
