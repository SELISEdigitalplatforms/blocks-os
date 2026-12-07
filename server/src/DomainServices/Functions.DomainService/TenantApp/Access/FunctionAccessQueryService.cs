using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Access
{
    /// <summary>
    /// Data of the "Who can call" panel: the function's resource, its IAM permission in one organization, the roles that
    /// have it and the users who hold it directly. Only the project of the request and only the resource of this
    /// function (read from the caller's working copy, never from the request) are read.
    /// </summary>
    public interface IFunctionAccessQueryService
    {
        Task<FunctionAccessPanelView> GetAsync(string tenantId, string userId, string functionId, string? organizationId, CancellationToken cancellationToken = default);

        /// <summary>Roles of the organization by text, paged, each with whether it has the function's permission.</summary>
        Task<AccessPage<AccessRoleView>> SearchRolesAsync(string tenantId, string userId, FunctionAccessQuery query, CancellationToken cancellationToken = default);

        /// <summary>Users who hold the function's permission directly in the organization, by text, paged.</summary>
        Task<AccessPage<AccessUserView>> SearchUsersAsync(string tenantId, string userId, FunctionAccessQuery query, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAccessQueryService"/>
    public sealed class FunctionAccessQueryService(
        IFunctionResourceUsage usage, IFunctionPermissionRepository permissions, IFunctionAccessQueryRepository iam) : IFunctionAccessQueryService
    {
        public const int MaxRolesWithAccess = 100;
        public const int MaxPageSize = 50;
        public const int MaxSearchChars = 100;
        public const int MaxPage = 10_000;

        public async Task<FunctionAccessPanelView> GetAsync(string tenantId, string userId, string functionId, string? organizationId, CancellationToken cancellationToken = default)
        {
            var context = await ResolveAsync(tenantId, userId, functionId, organizationId, cancellationToken);
            var organization = context.OrganizationId;
            var copy = context.Copy;
            if (context.Resource is null || copy is null)
                return new FunctionAccessPanelView(context.Resource, organization, false, false, null, [], 0, await RoleTotalAsync(tenantId, organization, cancellationToken), 0);

            var slugs = (copy.Roles ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToList();
            var roles = await iam.GetRolesAsync(tenantId, organization, slugs, MaxRolesWithAccess, cancellationToken);
            var users = await iam.SearchDirectUsersAsync(tenantId, organization, context.Resource, null, 0, 1, cancellationToken);
            return new FunctionAccessPanelView(
                context.Resource, organization, !copy.IsArchived, copy.IsArchived, copy.ItemId,
                [.. roles.Select(r => new AccessRoleView(r.Slug, r.Name, true))], slugs.Count,
                await RoleTotalAsync(tenantId, organization, cancellationToken), users.Total);
        }

        public async Task<AccessPage<AccessRoleView>> SearchRolesAsync(string tenantId, string userId, FunctionAccessQuery query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            var (page, size, search) = PageOf(query);
            var context = await ResolveAsync(tenantId, userId, query.FunctionId, query.OrganizationId, cancellationToken);
            var granted = new HashSet<string>(context.Copy?.Roles ?? [], StringComparer.Ordinal);
            var (items, total) = await iam.SearchRolesAsync(tenantId, context.OrganizationId, search, page * size, size, cancellationToken);
            return new AccessPage<AccessRoleView>([.. items.Select(r => new AccessRoleView(r.Slug, r.Name, granted.Contains(r.Slug)))], total, page, size);
        }

        public async Task<AccessPage<AccessUserView>> SearchUsersAsync(string tenantId, string userId, FunctionAccessQuery query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            var (page, size, search) = PageOf(query);
            var context = await ResolveAsync(tenantId, userId, query.FunctionId, query.OrganizationId, cancellationToken);
            if (context.Resource is null) return new AccessPage<AccessUserView>([], 0, page, size);
            var (items, total) = await iam.SearchDirectUsersAsync(tenantId, context.OrganizationId, context.Resource, search, page * size, size, cancellationToken);
            return new AccessPage<AccessUserView>([.. items.Select(u => new AccessUserView(u.Id, u.Name, u.Email))], total, page, size);
        }

        private sealed record PanelContext(string OrganizationId, string? Resource, Blocks.Genesis.Entities.Iam.Permission? Copy);

        /// <summary>Checks the function id and organization, then reads the resource and its copy in that organization.</summary>
        private async Task<PanelContext> ResolveAsync(string tenantId, string userId, string functionId, string? organizationId, CancellationToken cancellationToken)
        {
            WorkspaceService.RequireUser(userId);
            if (!WorkspacePathRules.IsFunctionId(functionId)) throw FunctionAppException.BadRequest("functionId is not a function id.");
            var organization = string.IsNullOrWhiteSpace(organizationId) ? FunctionAccessCatalog.DefaultOrganization : organizationId.Trim();
            if (!FunctionAccessCatalog.IsSafeOrganizationId(organization) || !await iam.OrganizationExistsAsync(tenantId, organization, cancellationToken))
                throw FunctionAppException.NotFound("No such organization.");

            var resource = await usage.DraftResourceAsync(tenantId, userId, functionId, cancellationToken);
            if (resource is null) return new PanelContext(organization, null, null);
            var copies = await permissions.GetByResourceAsync(tenantId, resource, cancellationToken);
            var copy = copies.Where(p => p.OrganizationId == organization).OrderBy(p => p.IsArchived).FirstOrDefault();
            return new PanelContext(organization, resource, copy);
        }

        private async Task<long> RoleTotalAsync(string tenantId, string organizationId, CancellationToken cancellationToken)
            => (await iam.SearchRolesAsync(tenantId, organizationId, null, 0, 1, cancellationToken)).Total;

        private static (int Page, int Size, string? Search) PageOf(FunctionAccessQuery query)
        {
            if (query.Page is < 0 or > MaxPage) throw FunctionAppException.BadRequest($"page is 0 to {MaxPage}.");
            if (query.PageSize is < 1 or > MaxPageSize) throw FunctionAppException.BadRequest($"pageSize is 1 to {MaxPageSize}.");
            if (query.Search is { Length: > MaxSearchChars }) throw FunctionAppException.BadRequest($"search is at most {MaxSearchChars} characters.");
            return (query.Page, query.PageSize, query.Search);
        }
    }
}
