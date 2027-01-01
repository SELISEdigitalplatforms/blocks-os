using Blocks.Genesis;

namespace Identifier.DomainService.Access
{
    /// <summary>Roles a person holds inside one project group. Derived, never stored.</summary>
    public static class ProjectRoles
    {
        public const string Owner = "owner";
        public const string Contributor = "contributor";
    }

    /// <summary>One menu and the actions granted inside it.</summary>
    public class MenuGrant
    {
        public string MenuId { get; set; } = string.Empty;
        public List<string> Actions { get; set; } = [];
    }

    public class GetMyAccessRequest
    {
        public string ProjectGroupId { get; set; } = string.Empty;
    }

    /// <summary>
    /// What the caller may see and do in one project group. Shapes the UI; secures nothing —
    /// every write re-checks independently through <see cref="ProjectPolicyAttribute"/>.
    /// </summary>
    public class GetMyAccessResponse : BaseResponse
    {
        public string Role { get; set; } = ProjectRoles.Contributor;
        public bool IsOwner { get; set; }

        /// <summary>Menus with at least one granted action. Owners get the whole catalog.</summary>
        public List<MenuGrant> Menus { get; set; } = [];

        /// <summary>
        /// Environments this person belongs to. Project menus govern the project pages only;
        /// environment membership still governs the environment itself. Returned so "no menus"
        /// is never displayed as "no access at all".
        /// </summary>
        public List<string> Environments { get; set; } = [];

        /// <summary>
        /// What the caller holds in each environment of the project where they are an accepted member, by tenant id:
        /// <c>["*"]</c> for an owner or full access, <c>[]</c> for a row without grants. Every value is <c>["*"]</c>
        /// while the member access check is <c>Off</c>, so an installation that has not turned it on behaves as before.
        /// </summary>
        public Dictionary<string, List<string>> EnvironmentAccess { get; set; } = [];

        /// <summary>The display name of the project's owner, or <c>null</c> when it cannot be found.</summary>
        public string? OwnerName { get; set; }
    }

    public class SaveAccessPolicyRequest
    {
        public string ProjectGroupId { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;

        /// <summary>Flat <c>menu::action</c> strings. Anything outside the catalog is rejected.</summary>
        public List<string> AccessPolicies { get; set; } = [];
    }

    public class SaveAccessPolicyResponse : BaseResponse
    {
        public List<string> AccessPolicies { get; set; } = [];
    }

    public class GetProjectFeaturesRequest
    {
        /// <summary>Nullable, so that an empty or blank value reaches the service like a missing one (os#599).</summary>
        public string? ProjectGroupId { get; set; } = string.Empty;
    }

    /// <summary>One operation of a grantable feature, as the owner's screen shows it.</summary>
    public class ProjectFeatureOperationItem
    {
        public string Id { get; set; } = string.Empty;
        public string? Label { get; set; }

        /// <summary>A warning shown next to the operation, or <c>null</c>.</summary>
        public string? Warn { get; set; }
    }

    /// <summary>One grantable console menu (feature) of the merged list documents. Never carries endpoints.</summary>
    public class ProjectFeatureItem
    {
        public string Id { get; set; } = string.Empty;
        public string? Label { get; set; }
        public string? Group { get; set; }
        public int? Order { get; set; }
        public string? Note { get; set; }
        public bool RootOnly { get; set; }
        public List<ProjectFeatureOperationItem> Operations { get; set; } = [];
    }

    /// <summary>Everything an owner can grant per environment, sorted by order, then id.</summary>
    public class GetProjectFeaturesResponse : BaseResponse
    {
        public List<ProjectFeatureItem> Features { get; set; } = [];
    }

    /// <summary>
    /// Replaces what a person holds. <see cref="Project"/> is the project page grants (left out: unchanged);
    /// <see cref="Environments"/> maps tenant ids to environment grants (an environment left out stays unchanged,
    /// <c>[]</c> removes everything there).
    /// </summary>
    public class SaveProjectAccessRequest
    {
        public string ProjectGroupId { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;
        public List<string>? Project { get; set; }
        public Dictionary<string, List<string>?>? Environments { get; set; }
    }

    /// <summary>The stored values of what was sent.</summary>
    public class SaveProjectAccessResponse : BaseResponse
    {
        public List<string>? Project { get; set; }
        public Dictionary<string, List<string>> Environments { get; set; } = [];
    }

    /// <summary>
    /// One resolution of "who is this caller in this project group", done once per request and
    /// reused by the filter and the services behind it.
    /// </summary>
    public sealed class ProjectAccessContext
    {
        public const string HttpItemsKey = "blocks-os::project-access-context";

        public string ProjectGroupId { get; init; } = string.Empty;
        public List<string> TenantIds { get; init; } = [];
        public bool IsOwner { get; init; }
        public bool IsMember { get; init; }

        /// <summary>The caller's id at resolution time. Carried for diagnostics on a denial.</summary>
        public string UserId { get; init; } = string.Empty;

        /// <summary>How many rows the caller holds in the group, and how many carry IsCreator.</summary>
        public int RowCount { get; init; }

        public int OwnerRowCount { get; init; }

        /// <summary>Union of the member's rows in the group, already intersected with the catalog.</summary>
        public HashSet<string> Policies { get; init; } = [];
    }
}
