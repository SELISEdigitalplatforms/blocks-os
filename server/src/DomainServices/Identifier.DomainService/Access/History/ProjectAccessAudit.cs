using MongoDB.Bson.Serialization.Attributes;

namespace Identifier.DomainService.Access.History
{
    /// <summary>The kinds of change the access history records (SPEC38 §6.1).</summary>
    public static class ProjectAccessChangeKinds
    {
        public const string AccessChanged = "AccessChanged";
        public const string Invited = "Invited";
        public const string Joined = "Joined";
        public const string Removed = "Removed";
        public const string OwnershipTransferred = "OwnershipTransferred";

        public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
        {
            AccessChanged, Invited, Joined, Removed, OwnershipTransferred
        };
    }

    /// <summary>A person as they were at the time of a change.</summary>
    public sealed class ProjectAccessAuditPerson
    {
        public string UserId { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string? Email { get; set; }
    }

    /// <summary>One environment of a change: its name then, and the row's <c>FeatureGrants</c> before and after.</summary>
    public sealed class ProjectAccessAuditEnvironment
    {
        public string TenantId { get; set; } = string.Empty;
        public string? Name { get; set; }

        /// <summary><c>null</c> where the person had no row, or the row held none.</summary>
        public List<string>? Before { get; set; }

        /// <summary><c>null</c> where the person has no row now, or the row holds none.</summary>
        public List<string>? After { get; set; }
    }

    /// <summary>The project menus (<c>AccessPolicies</c>) before and after a change.</summary>
    public sealed class ProjectAccessAuditProject
    {
        public List<string> Before { get; set; } = [];
        public List<string> After { get; set; } = [];
    }

    /// <summary>
    /// One entry of a project's access history (collection <c>ProjectAccessAudits</c> in the root database): one person
    /// and one event. Written once, after the change it records; never changed or deleted by the product.
    /// </summary>
    [BsonIgnoreExtraElements]
    public sealed class ProjectAccessAudit
    {
        public const string CollectionName = "ProjectAccessAudits";

        [BsonId]
        public string ItemId { get; set; } = string.Empty;

        /// <summary>The project.</summary>
        public string TenantGroupId { get; set; } = string.Empty;

        /// <summary>One of <see cref="ProjectAccessChangeKinds"/>.</summary>
        public string Kind { get; set; } = string.Empty;

        /// <summary>UTC, the time of the change.</summary>
        public DateTime CreatedDate { get; set; }

        /// <summary>The person; for a transfer the new owner.</summary>
        public string UserId { get; set; } = string.Empty;

        public string? Name { get; set; }
        public string? Email { get; set; }

        /// <summary>Who made the change, as at that time; <c>null</c> when unknown.</summary>
        public ProjectAccessAuditPerson? ChangedBy { get; set; }

        public List<ProjectAccessAuditEnvironment> Environments { get; set; } = [];

        /// <summary>The project menus before and after, or <c>null</c> when they did not change.</summary>
        public ProjectAccessAuditProject? Project { get; set; }

        /// <summary>An access change newly gave an operation with a warning, or a whole environment (§6.2).</summary>
        public bool Sensitive { get; set; }

        /// <summary>For <see cref="ProjectAccessChangeKinds.Invited"/>: the person had a row in the project before.</summary>
        public bool AlreadyMember { get; set; }

        /// <summary>For <see cref="ProjectAccessChangeKinds.Removed"/>: the person has rows left in the project.</summary>
        public bool StillMember { get; set; }
    }

    /// <summary>One page of a project's access history, filtered as the owner asked.</summary>
    public sealed class ProjectAccessAuditQuery
    {
        public string TenantGroupId { get; set; } = string.Empty;
        public int Page { get; set; }
        public int PageSize { get; set; } = 10;
        public string? UserId { get; set; }

        /// <summary>Already trimmed and at least 3 characters; matched as literal text, never as a pattern.</summary>
        public string? Search { get; set; }

        /// <summary><c>name</c> or <c>email</c>.</summary>
        public string SearchField { get; set; } = "name";

        public List<string> Environments { get; set; } = [];
        public List<string> Kinds { get; set; } = [];
    }
}
