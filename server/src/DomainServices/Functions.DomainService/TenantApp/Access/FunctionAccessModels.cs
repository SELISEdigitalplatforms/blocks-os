namespace Functions.DomainService.TenantApp.Access
{
    /// <summary>A role of the project's IAM: display name and slug (what a token carries).</summary>
    public sealed record AccessRoleView(string Slug, string Name, bool HasAccess);

    /// <summary>A user who holds the function's permission directly (not by a role) in the organization.</summary>
    public sealed record AccessUserView(string Id, string Name, string? Email);

    /// <summary>One page of a search.</summary>
    public sealed record AccessPage<T>(IReadOnlyList<T> Items, long Total, int Page, int PageSize);

    /// <summary>
    /// The "Who can call" panel of one function for one organization. <see cref="Resource"/> is the function's
    /// <c>access.resource</c> in the caller's working copy (null = none). <see cref="Registered"/>: an active IAM permission
    /// exists for it in the organization; <see cref="PermissionId"/> is that copy's id (what IAM's role assign takes).
    /// <see cref="RolesWithAccess"/> holds at most <see cref="FunctionAccessQueryService.MaxRolesWithAccess"/> roles;
    /// <see cref="RolesWithAccessTotal"/> counts them all.
    /// </summary>
    public sealed record FunctionAccessPanelView(
        string? Resource,
        string OrganizationId,
        bool Registered,
        bool Archived,
        string? PermissionId,
        IReadOnlyList<AccessRoleView> RolesWithAccess,
        int RolesWithAccessTotal,
        long RoleTotal,
        long DirectUserTotal);

    /// <summary>A search of roles or users: organization (default <c>default</c>), text, page (from 0) and page size (1 to 50).</summary>
    public sealed record FunctionAccessQuery(string FunctionId, string? OrganizationId, string? Search = null, int Page = 0, int PageSize = 20);
}
