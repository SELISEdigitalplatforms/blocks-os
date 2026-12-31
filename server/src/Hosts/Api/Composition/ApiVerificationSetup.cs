using Blocks.Genesis;
using Configuration.DomainService.ApiVerification;

namespace Api.Composition;

/// <summary>
/// Switches on the shared captcha and MFA check of Genesis for named endpoints (spec §6.7). Only the API host opts in;
/// workers take the package but not the check. The captcha secret comes from Blocks Secrets of the call's
/// environment, and MFA uses Genesis's HTTP version, which calls blocks-iam at <c>BLOCKS_IAM_BASE_URL</c>.
/// </summary>
public static class ApiVerificationSetup
{
    public static IServiceCollection AddApiVerificationCheck(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddApiVerification<ApiVerificationCaptchaSecret>();
        return services;
    }
}
