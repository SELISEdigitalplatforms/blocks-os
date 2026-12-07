using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;

namespace Identifier.DomainService.PlatformAdmin.Access
{
    /// <summary>
    /// The authorization policy every platform admin controller carries at class level
    /// (<c>[Authorize(Policy = PlatformAdminPolicy.Name)]</c>), so an action added later is covered without anyone
    /// remembering to. It runs <see cref="IPlatformAdminAccess.Evaluate"/>; each action adds its own permission with
    /// <c>[ProtectedEndPoint]</c>, and both must pass.
    /// </summary>
    public static class PlatformAdminPolicy
    {
        public const string Name = "PlatformAdmin";
    }

    public sealed class PlatformAdminRequirement : IAuthorizationRequirement
    {
    }

    public sealed partial class PlatformAdminAuthorizationHandler : AuthorizationHandler<PlatformAdminRequirement>
    {
        private readonly IPlatformAdminAccess _access;
        private readonly ILogger<PlatformAdminAuthorizationHandler> _logger;

        public PlatformAdminAuthorizationHandler(IPlatformAdminAccess access, ILogger<PlatformAdminAuthorizationHandler> logger)
        {
            _access = access;
            _logger = logger;
        }

        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PlatformAdminRequirement requirement)
        {
            ArgumentNullException.ThrowIfNull(context);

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

        [LoggerMessage(Level = LogLevel.Information, Message = "Platform admin access denied. Outcome={Outcome}")]
        private static partial void LogDenied(ILogger logger, PlatformAdminAccessOutcome outcome);
    }
}
