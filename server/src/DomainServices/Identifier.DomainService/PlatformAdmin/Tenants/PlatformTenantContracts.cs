using Blocks.Genesis;

namespace Identifier.DomainService.PlatformAdmin.Tenants
{
    /// <summary>Query of the platform admin's tenant list. <see cref="Page"/> is 0-based, as in Genesis's BaseGetsRequest.</summary>
    public sealed class GetPlatformTenantsRequest
    {
        public const int DefaultPageSize = 20;
        public const int MaxPageSize = 100;
        public const int MaxSearchLength = 100;
        public const int MaxEnvironmentLength = 50;

        public int Page { get; set; }
        public int PageSize { get; set; } = DefaultPageSize;

        /// <summary>Case-insensitive part of the tenant's name or id.</summary>
        public string? Search { get; set; }

        /// <summary>Exact environment name (dev, stg, prod, ...).</summary>
        public string? Environment { get; set; }

        public bool? IsDisabled { get; set; }
    }

    /// <summary>
    /// One tenant as the platform admin sees it. Built field by field from a projection, never from the Tenant entity:
    /// the tenant document also holds its connection string, salt and token signing parameters, which must never leave
    /// the server.
    /// </summary>
    public sealed class PlatformTenantItem
    {
        public string TenantId { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string? Environment { get; set; }
        public string? TenantGroupId { get; set; }
        public bool IsDisabled { get; set; }
        public bool IsRootTenant { get; set; }
        public IReadOnlyList<string> Domains { get; init; } = [];
        public DateTime? CreatedDate { get; set; }
        public string? CreatedBy { get; set; }
    }

    public sealed class GetPlatformTenantsResponse : BaseResponse
    {
        public IReadOnlyList<PlatformTenantItem> Tenants { get; init; } = [];
        public long TotalCount { get; set; }
        public int Page { get; set; }
        public int PageSize { get; set; }
    }

    /// <summary>Whether the current caller is a platform admin, and what they may do; for the console's menu.</summary>
    public sealed class PlatformAdminAccessResponse : BaseResponse
    {
        public bool IsPlatformAdmin { get; set; }
        public bool CanReadTenants { get; set; }
    }
}
