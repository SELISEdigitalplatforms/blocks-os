using Blocks.Secrets.Catalog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Storage.DomainService.Certificates;
using Storage.DomainService.ContentAccess;

namespace Api.Composition.Logic;

/// <summary>
/// What logic's <c>RegisterCommonInternalServices</c> registered and the split moved: content access, certificate storage and
/// the secret catalog (all internal to their projects, reached through InternalsVisibleTo), plus the logic-shaped reads of
/// Project, People and Service. The logic area (stage B2) calls this once.
/// </summary>
public static class LogicSharedRegistrations
{
    public static IServiceCollection AddLogicSharedServices(this IServiceCollection services)
    {
        services.AddContentAccess();
        services.AddCertificateStorage();
        services.AddSecretCatalog();
        services.TryAddScoped<LogicProjectReader>();
        services.TryAddScoped<LogicPeopleReader>();
        services.TryAddScoped<LogicServiceReader>();
        return services;
    }
}
