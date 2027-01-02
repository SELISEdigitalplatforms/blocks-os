using Blocks.Genesis;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Captcha.V3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.ApiVerification;

public static class ApiVerificationServiceCollectionExtensions
{
    /// <summary>The rule APIs' services: catalog, rules, captcha and MFA availability.</summary>
    public static IServiceCollection AddApiVerificationRules(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddCaptchaApiRuleGuard();
        services.TryAddSingleton<IApiVerificationCatalog, ApiVerificationCatalog>();
        services.TryAddSingleton<IMfaAvailability, MfaAvailability>();
        services.TryAddScoped<IApiVerificationService, ApiVerificationService>();
        return services;
    }

    /// <summary>
    /// The check that keeps the last usable captcha configuration while a rule needs it. Registered wherever the
    /// captcha service is, the worker included (import and environment copy).
    /// </summary>
    public static IServiceCollection AddCaptchaApiRuleGuard(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IKeyValueStore, MongoKeyValueStore>();
        services.TryAddSingleton<IApiVerificationRuleStore, ApiVerificationRuleStore>();
        services.TryAddScoped<ICaptchaV3Store, CaptchaV3Store>();
        services.TryAddScoped<ICaptchaUsability, CaptchaUsability>();
        services.TryAddScoped<ICaptchaApiRuleGuard, CaptchaApiRuleGuard>();
        return services;
    }
}
