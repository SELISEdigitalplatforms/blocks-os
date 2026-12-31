using Blocks.Billing;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Api.Composition.BillingGuard;

/// <summary>
/// The custom domains a project uses, for <see cref="BillingOperations.DomainConfigure"/> (billing's rule counts them against the
/// plan's <c>custom-domains</c>): the distinct custom domains (not the platform's own sub-domains) across the environments of the
/// caller's project. Configuring a domain the project already has adds nothing, so it is not checked (a retry, a re-verify).
/// </summary>
internal sealed class CustomDomainUsageCounter(ITenants tenants, IProjectRepository projects) : IBillingUsageCounter
{
    public string Operation => BillingOperations.DomainConfigure;

    public async Task<BillingUsageCount> CountAsync(ActionExecutingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tenantId = BlocksContext.GetContext()?.TenantId;
        if (string.IsNullOrWhiteSpace(tenantId)) return BillingUsageCount.NotCounted;
        var tenant = tenants.GetTenantByID(tenantId);
        if (tenant is null) return BillingUsageCount.NotCounted;

        var environments = string.IsNullOrWhiteSpace(tenant.TenantGroupId)
            ? null
            : await projects.GetByGroupIdAsync(tenant.TenantGroupId).ConfigureAwait(false);
        var applications = environments is { Count: > 0 }
            ? environments.SelectMany(e => e.Applications ?? [])
            : tenant.Applications ?? [];

        var custom = applications
            .Where(a => IsCustom(a.Domain, a.DomainType))
            .Select(a => Normalize(a.Domain))
            .Where(d => d.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

        var requested = Normalize(RequestedDomain(context));
        if (requested.Length > 0 && custom.Contains(requested)) return BillingUsageCount.Nothing;
        return new BillingUsageCount(custom.Count);
    }

    private static bool IsCustom(string? domain, DomainType type) =>
        (type == DomainType.Unspecified ? IdentifierHelper.ResolveDomainType(Normalize(domain)) : type) == DomainType.Custom;

    private static string? RequestedDomain(ActionExecutingContext context) =>
        context.ActionArguments.Values.OfType<ConfigureDomainRequest>().FirstOrDefault()?.CookieDomain;

    // As DomainManagementService: domains are stored as "https://x", "x", with a trailing slash or in mixed case.
    internal static string Normalize(string? domain) =>
        (domain ?? string.Empty)
            .Trim()
            .Replace("https://", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("http://", string.Empty, StringComparison.OrdinalIgnoreCase)
            .TrimEnd('/')
            .ToLowerInvariant();
}
