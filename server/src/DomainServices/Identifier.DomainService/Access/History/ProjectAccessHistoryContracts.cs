using Blocks.Genesis;

namespace Identifier.DomainService.Access.History
{
    /// <summary>Query of <c>GET ProjectAccess/History</c> (SPEC38 §6.3).</summary>
    public class GetProjectAccessHistoryRequest
    {
        /// <summary>Nullable, so that an empty or blank value reaches the service like a missing one (os#599).</summary>
        public string? ProjectGroupId { get; set; } = string.Empty;

        /// <summary>From 0; below 0 counts as 0.</summary>
        public int Page { get; set; }

        /// <summary>Default 10; below 1 counts as 10, above 100 as 100.</summary>
        public int PageSize { get; set; } = ProjectAccessHistoryLimits.DefaultPageSize;

        /// <summary>One person, optional.</summary>
        public string? UserId { get; set; }

        /// <summary>Ignored under 3 characters after trimming; matched as literal text.</summary>
        public string? Search { get; set; }

        /// <summary><c>name</c> (default) or <c>email</c>.</summary>
        public string? SearchField { get; set; }

        /// <summary>Tenant ids: entries that name one of them, and every transfer.</summary>
        public List<string>? Environments { get; set; }

        /// <summary>Kinds of <see cref="ProjectAccessChangeKinds"/>.</summary>
        public List<string>? Changes { get; set; }
    }

    public static class ProjectAccessHistoryLimits
    {
        public const int DefaultPageSize = 10;
        public const int MaxPageSize = 100;
        public const int MinSearchLength = 3;
        public const string SearchByName = "name";
        public const string SearchByEmail = "email";
    }

    public class ProjectAccessHistoryPerson
    {
        public string UserId { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string? Email { get; set; }

        /// <summary>The person has a row in the project now.</summary>
        public bool InProject { get; set; }
    }

    public class ProjectAccessHistoryChangedBy
    {
        public string UserId { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string? Email { get; set; }
    }

    public class ProjectAccessHistoryEnvironment
    {
        public string TenantId { get; set; } = string.Empty;
        public string? Name { get; set; }
        public List<string>? Before { get; set; }
        public List<string>? After { get; set; }
    }

    public class ProjectAccessHistoryProject
    {
        public List<string> Before { get; set; } = [];
        public List<string> After { get; set; } = [];
    }

    public class ProjectAccessHistoryEntry
    {
        public string ItemId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public DateTime CreatedDate { get; set; }
        public ProjectAccessHistoryPerson Person { get; set; } = new();
        public ProjectAccessHistoryChangedBy? ChangedBy { get; set; }
        public List<ProjectAccessHistoryEnvironment> Environments { get; set; } = [];
        public ProjectAccessHistoryProject? Project { get; set; }
        public bool Sensitive { get; set; }
        public bool AlreadyMember { get; set; }
        public bool StillMember { get; set; }
    }

    public class GetProjectAccessHistoryResponse : BaseResponse
    {
        public long TotalCount { get; set; }
        public List<ProjectAccessHistoryEntry> Changes { get; set; } = [];
    }
}
