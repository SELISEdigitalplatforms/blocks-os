using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;

namespace Identifier.DomainService.PlatformAdmin.Access
{
    /// <summary>
    /// Keeps a controller's root tenant data to members of the root project. Put it on the controller class, so an action
    /// added later is covered too; each action's own <c>[ProtectedEndPoint]</c> still runs. Put it on single actions only
    /// where other actions of the controller still serve callers the guard would refuse (say why on the controller).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Why: every console user signs in to the root tenant as <c>clouduser</c>, and <c>clouduser</c> holds every root
    /// permission (Genesis checks an impersonated token's permissions in the root tenant, so a project member's role has
    /// to find them there). A plain console token, not impersonated, therefore passed <c>[ProtectedEndPoint]</c> on the
    /// root tenant's own data.
    /// </para>
    /// <para>
    /// The rule, decided on the token's tenant (<c>tenant_id</c>, the tenant the request reads and writes):
    /// <list type="bullet">
    ///   <item>not the root tenant: not touched (a user impersonated into their own project, a construct app's own token,
    ///   a project's service credential);</item>
    ///   <item>the root tenant: only an impersonation into root signed by root gets in
    ///   (<see cref="IPlatformAdminAccess.Evaluate"/>; IAM lets only members of the root project impersonate into it).
    ///   A plain console token is refused.</item>
    /// </list>
    /// </para>
    /// <para>
    /// Temporary: the Genesis-wide root tenant guard (a middleware with the same rule for every endpoint) replaces it.
    /// </para>
    /// </remarks>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
    public sealed class RootTenantGuardAttribute : AuthorizeAttribute
    {
        public RootTenantGuardAttribute()
        {
            Policy = RootTenantGuardPolicy.Name;
        }
    }

    /// <summary>The policy behind <see cref="RootTenantGuardAttribute"/>.</summary>
    public static class RootTenantGuardPolicy
    {
        public const string Name = "RootTenantGuard";
    }

    public sealed class RootTenantGuardRequirement : IAuthorizationRequirement
    {
    }

    public sealed partial class RootTenantGuardAuthorizationHandler : AuthorizationHandler<RootTenantGuardRequirement>
    {
        private readonly IPlatformAdminAccess _access;
        private readonly ILogger<RootTenantGuardAuthorizationHandler> _logger;

        public RootTenantGuardAuthorizationHandler(IPlatformAdminAccess access, ILogger<RootTenantGuardAuthorizationHandler> logger)
        {
            _access = access;
            _logger = logger;
        }

        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, RootTenantGuardRequirement requirement)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (!_access.TargetsRootTenant())
            {
                context.Succeed(requirement);
                return Task.CompletedTask;
            }

            var outcome = _access.Evaluate();
            if (outcome == PlatformAdminAccessOutcome.Allowed)
            {
                context.Succeed(requirement);
            }
            else
            {
                // The outcome only: no tenant, user or token detail in the log.
                LogDenied(_logger, outcome);
                context.Fail(new AuthorizationFailureReason(this, outcome.ToString()));
            }

            return Task.CompletedTask;
        }

        [LoggerMessage(Level = LogLevel.Warning, Message = "Root tenant access denied. Outcome={Outcome}")]
        private static partial void LogDenied(ILogger logger, PlatformAdminAccessOutcome outcome);
    }
}
