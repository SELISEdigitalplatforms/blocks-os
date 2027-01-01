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
/// caller's project. A domain is saved first (<see cref="UpdateProjectRequest"/>) and configured afterwards
/// (<see cref="ConfigureDomainRequest"/>), so the limit bites on the save. What adds no custom domain is not checked: configuring
/// or saving one the project already has (a retry, a re-verify), a platform sub-domain, a removal, and renaming a custom domain.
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
            .ToList();
        var used = custom.ToHashSet(StringComparer.Ordinal);

        var update = context.ActionArguments.Values.OfType<UpdateProjectRequest>().FirstOrDefault();
        if (update is { Action: ApplicationAction.Delete }) return BillingUsageCount.Nothing;

        var requested = Normalize(update is null ? RequestedDomain(context) : update.Application?.Domain);
        if (requested.Length > 0 && used.Contains(requested)) return BillingUsageCount.Nothing;
        if (update is not null)
        {
            if (requested.Length == 0 || !IsCustom(requested, DomainType.Unspecified)) return BillingUsageCount.Nothing;
            if (update.Action == ApplicationAction.Edit && Replaces(custom, Normalize(update.ApplicationDomain))) return BillingUsageCount.Nothing;
        }

        return new BillingUsageCount(used.Count);
    }

    /// <summary>The edit frees <paramref name="previous"/>: a custom domain saved once. One saved in two environments stays in use.</summary>
    private static bool Replaces(List<string> custom, string previous) =>
        previous.Length > 0 && custom.Count(d => string.Equals(d, previous, StringComparison.Ordinal)) == 1;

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
