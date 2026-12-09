using Devops.DomainService.Deployment.Models;
using Identifier.DomainService.Projects;
using IReleaseDriverService = ReleaseDriver.IReleaseDriverService;
using CustomDomainUsage = ReleaseDriver.CustomDomainUsage;

namespace Api.Composition.Os;

/// <summary>
/// The domain delete guard's lookup (<see cref="IRepositoryDomainUsage"/>) over the in-process Release driver. The
/// driver is scoped and the project service that calls this is a singleton, so each lookup resolves the driver in a
/// scope of its own instead of capturing one. Any failure answers <c>Checked = false</c>, which the guard refuses
/// (fails closed): a domain is never torn down because the lookup could not be made. A domain whose host the driver
/// does not accept as a custom domain (<see cref="CustomDomainHost.IsValid"/>, e.g. <c>http://localhost:3000</c>) is
/// answered "not in use" without asking: no repository can hold such a host, and the driver would refuse the lookup,
/// which would otherwise leave that application impossible to delete.
/// </summary>
internal sealed class RepositoryDomainUsageAdapter(
    IServiceScopeFactory scopeFactory,
    ILogger<RepositoryDomainUsageAdapter> logger) : IRepositoryDomainUsage
{
    private static readonly RepositoryDomainUsageResult NotChecked = new(Checked: false, InUse: false, RepoName: null);
    private static readonly RepositoryDomainUsageResult NotACustomDomain = new(Checked: true, InUse: false, RepoName: null);

    public async Task<RepositoryDomainUsageResult> GetUsageAsync(string projectId, string domain)
    {
        try
        {
            if (!CustomDomainHost.IsValid(CustomDomainHost.Normalize(domain)))
            {
                return NotACustomDomain;
            }

            await using var scope = scopeFactory.CreateAsyncScope();
            var driver = scope.ServiceProvider.GetRequiredService<IReleaseDriverService>();
            var response = await driver.GetCustomDomainUsageAsync(projectId, domain);

            if (response is not { IsSuccess: true, Data: CustomDomainUsage usage })
            {
                logger.LogWarning(
                    "Custom domain usage lookup was not answered for tenant {TenantId} and domain {Domain} (status {StatusCode}).",
                    projectId, domain, response?.StatusCode);
                return NotChecked;
            }

            return new RepositoryDomainUsageResult(Checked: true, InUse: usage.InUse, RepoName: usage.RepoName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Custom domain usage lookup failed for tenant {TenantId} and domain {Domain}.", projectId, domain);
            return NotChecked;
        }
    }
}
