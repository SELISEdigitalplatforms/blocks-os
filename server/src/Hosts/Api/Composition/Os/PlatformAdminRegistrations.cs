using Identifier.DomainService.PlatformAdmin.Access;
using Identifier.DomainService.PlatformAdmin.Banners;
using Identifier.DomainService.PlatformAdmin.Certificates;
using Identifier.DomainService.PlatformAdmin.Tenants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Api.Composition.Os;

/// <summary>
/// The platform admin (impersonated into the root tenant): the policy every platform admin controller carries, its
/// access check, and the services behind its endpoints. Registered by the Api's os area only: the workers serve no
/// platform admin endpoint, and an <see cref="IAuthorizationHandler"/> there would change what each worker part resolves.
/// </summary>
internal static class PlatformAdminRegistrations
{
    public static IServiceCollection AddPlatformAdmin(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Scoped: the access check reads the request's BlocksContext.
        services.AddScoped<IPlatformAdminAccess, PlatformAdminAccess>();
        services.AddScoped<IAuthorizationHandler, PlatformAdminAuthorizationHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(PlatformAdminPolicy.Name, policy => policy.RequireAuthenticatedUser().AddRequirements(new PlatformAdminRequirement()));

        // [RootTenantGuard] (os Secrets, logic Secret): every area's controllers share this host's policies.
        services.AddScoped<IAuthorizationHandler, RootTenantGuardAuthorizationHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(RootTenantGuardPolicy.Name, policy => policy.RequireAuthenticatedUser().AddRequirements(new RootTenantGuardRequirement()));
        services.AddScoped<IPlatformTenantService, PlatformTenantService>();
        services.AddScoped<ITenantCertificateRenewalService, TenantCertificateRenewalService>();

        // Banners: the live list is cached per instance (IMemoryCache), and every write on this instance clears it.
        services.AddMemoryCache();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IActivePlatformBannerService, ActivePlatformBannerService>();
        services.AddScoped<IPlatformBannerService, PlatformBannerService>();
        return services;
    }
}
