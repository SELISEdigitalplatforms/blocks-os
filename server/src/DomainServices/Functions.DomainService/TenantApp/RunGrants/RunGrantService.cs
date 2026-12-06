using System.Security.Claims;
using System.Text.RegularExpressions;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Service;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Functions.DomainService.TenantApp.RunGrants
{
    /// <summary>Hold a grant for a run (function code, with the caller's own token).</summary>
    public sealed record RunGrantHoldRequest(string? RunId, string? FunctionId, int? MaxAttempts);

    /// <summary>A held grant: when it ends. Never the grant id.</summary>
    public sealed record RunGrantHeldView(string RunId, DateTimeOffset ExpiresAt);

    /// <summary>
    /// Whether run grants are on, and their limits (the migration tool reads it). <paramref name="ActionGrants"/>: this OS
    /// also holds grants for Action runs of functions with the setting <c>actionGrantAttempts</c>.
    /// </summary>
    public sealed record RunGrantStatusView(bool Enabled, int Minutes, int MaxAttempts, bool ActionGrants);

    /// <summary>One attempt's token (from the blocks-functions service; the tenant is the one its door read).</summary>
    public sealed record RunGrantTokenRequest(string? TenantId, string? RunId, string? FunctionId, int? Attempt, string? Pod);

    /// <summary>The fresh token of one attempt.</summary>
    public sealed record RunGrantTokenView(string AccessToken);

    /// <summary>The run ended: its grant goes (from the blocks-functions service).</summary>
    public sealed record RunGrantReleaseRequest(string? TenantId, string? RunId, string? FunctionId, string? Pod);

    /// <summary>The version material of the validated caller token IAM checks on every exchange.</summary>
    public sealed record RunGrantCallerVersion(string? TokenVersion, string? SecurityStamp)
    {
        /// <summary>Read from the validated token of this request, and only when it is the caller's own.</summary>
        public static RunGrantCallerVersion From(ClaimsPrincipal? user, BlocksContext? caller)
        {
            if (user?.Identity is not ClaimsIdentity { IsAuthenticated: true } identity
                || caller is null
                || !string.Equals(identity.FindFirst(BlocksContext.USER_ID_CLAIM)?.Value, caller.UserId, StringComparison.Ordinal))
            {
                return new RunGrantCallerVersion(null, null);
            }

            return new RunGrantCallerVersion(
                identity.FindFirst(DelegationGrantFactory.TokenVersionClaim)?.Value,
                identity.FindFirst(DelegationGrantFactory.SecurityStampClaim)?.Value);
        }
    }

    /// <summary>The stores and writers run grants use (keeps the service's constructor small).</summary>
    public sealed record RunGrantParts(IRunGrantStore Store, IDelegationGrantStore Grants, IRunGrantRedeemer Redeemer, IFunctionAppAuditWriter Audit);

    /// <summary>
    /// Run grants: the old platform's delegated retries. When an async run of a token function is accepted, its code
    /// holds a grant with the caller's own (still valid) token; each later attempt asks for a fresh token of that
    /// caller through the blocks-functions service door, once per attempt. The grant lives at most 2 hours and goes
    /// when the run ends.
    /// </summary>
    public interface IRunGrantService
    {
        RunGrantStatusView Status();

        Task<RunGrantHeldView> HoldAsync(BlocksContext? caller, RunGrantCallerVersion version, RunGrantHoldRequest? request, CancellationToken cancellationToken = default);

        Task<RunGrantTokenView> TokenAsync(string? bearerToken, RunGrantTokenRequest? request, CancellationToken cancellationToken = default);

        Task ReleaseAsync(string? bearerToken, RunGrantReleaseRequest? request, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IRunGrantService"/>
    public sealed partial class RunGrantService(
        IOptions<FunctionAppOptions> options,
        RunGrantParts parts,
        IServiceCallerAuthenticator auth,
        ILogger<RunGrantService> logger,
        TimeProvider? clock = null) : IRunGrantService
    {
        private const string Off = "Run grants are off.";
        private const string RunIdKey = "runId";
        private const string FunctionIdKey = "functionId";

        /// <summary>Attempt 1 of an HTTP run runs with the caller's own token.</summary>
        private const int FirstHttpAttempt = 2;
        private readonly FunctionAppOptions.RunGrantOptions _options = options.Value.RunGrants;
        private readonly TimeProvider _clock = clock ?? TimeProvider.System;

        [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9-]{0,63}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex RunIdPattern();

        [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex FunctionIdPattern();

        public RunGrantStatusView Status()
            => new(_options.Enabled, (int)RunGrantHolds.LifeOf(_options).TotalMinutes, FunctionAppOptions.RunGrantOptions.MaxAttemptsLimit, ActionGrants: true);

        public async Task<RunGrantHeldView> HoldAsync(BlocksContext? caller, RunGrantCallerVersion version, RunGrantHoldRequest? request, CancellationToken cancellationToken = default)
        {
            RequireOn();
            if (caller is null || !caller.IsAuthenticated || string.IsNullOrWhiteSpace(caller.UserId) || !FunctionAppTenantIds.IsValid(caller.TenantId))
            {
                throw FunctionAppException.BadRequest("Only a signed-in user of the project can hold a run grant.");
            }

            var (runId, functionId) = RequireRun(request?.RunId, request?.FunctionId);
            if (ActionRunIds.IsReserved(runId)) throw FunctionAppException.BadRequest("Run ids of the version 5 GUID shape are kept for Action runs; use another run id.");
            var maxAttempts = request?.MaxAttempts ?? 0;
            if (maxAttempts < 2 || maxAttempts > FunctionAppOptions.RunGrantOptions.MaxAttemptsLimit)
            {
                throw FunctionAppException.BadRequest($"maxAttempts must be 2 to {FunctionAppOptions.RunGrantOptions.MaxAttemptsLimit}.");
            }

            // IAM compares both on every exchange; without them no token could ever be minted (old rule).
            if (string.IsNullOrWhiteSpace(version.TokenVersion) || string.IsNullOrWhiteSpace(version.SecurityStamp))
            {
                throw FunctionAppException.BadRequest("The caller token has no version material; it cannot be delegated.");
            }

            var plan = new RunGrantHoldPlan(caller, version.TokenVersion, version.SecurityStamp, runId, functionId, maxAttempts, FirstHttpAttempt);
            var (outcome, expiresAt) = await RunGrantHolds.HoldAsync(parts, plan, _options, _clock.GetUtcNow());
            if (outcome != RunGrantHoldOutcome.Held) throw HoldRefusal(outcome, caller.TenantId);

            await parts.Audit.WriteAsync(caller.TenantId, "runGrant.hold", caller.UserId,
                new Dictionary<string, string> { [RunIdKey] = runId, [FunctionIdKey] = functionId, ["maxAttempts"] = maxAttempts.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                cancellationToken);
            return new RunGrantHeldView(runId, expiresAt);
        }

        public async Task<RunGrantTokenView> TokenAsync(string? bearerToken, RunGrantTokenRequest? request, CancellationToken cancellationToken = default)
        {
            auth.RequireCallback(bearerToken);
            RequireOn();
            FunctionAppTenantIds.Require(request?.TenantId);
            var tenantId = request!.TenantId!;
            var (runId, functionId) = RequireRun(request.RunId, request.FunctionId);
            var attempt = request.Attempt ?? 0;
            // Attempt 1 is served only by an Action run's grant; an HTTP run's grant answers it as already used (409).
            if (attempt < 1 || attempt > FunctionAppOptions.RunGrantOptions.MaxAttemptsLimit)
            {
                throw FunctionAppException.BadRequest($"attempt must be 1 to {FunctionAppOptions.RunGrantOptions.MaxAttemptsLimit}.");
            }

            var take = await parts.Store.TakeAttemptAsync(tenantId, runId, functionId, attempt, _clock.GetUtcNow());
            var details = AuditDetails(runId, functionId, request.Pod);
            details["attempt"] = attempt.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (take.Outcome != RunGrantTakeOutcome.Taken)
            {
                details["refused"] = take.Outcome.ToString();
                await parts.Audit.WriteAsync(tenantId, "runGrant.token", "service", details, cancellationToken);
                throw TakeRefusal(take.Outcome);
            }

            var token = await parts.Redeemer.RedeemAsync(tenantId, take.GrantId!, cancellationToken);
            details["issued"] = token is null ? "false" : "true";
            await parts.Audit.WriteAsync(tenantId, "runGrant.token", "service", details, cancellationToken);
            return token is null
                ? throw FunctionAppException.Unavailable("IAM did not issue a token for this run (the user may be inactive, changed, or IAM is down).")
                : new RunGrantTokenView(token);
        }

        public async Task ReleaseAsync(string? bearerToken, RunGrantReleaseRequest? request, CancellationToken cancellationToken = default)
        {
            auth.RequireCallback(bearerToken);
            FunctionAppTenantIds.Require(request?.TenantId);
            var tenantId = request!.TenantId!;
            var (runId, functionId) = RequireRun(request.RunId, request.FunctionId);
            // Works while the switch is off too: a grant held before it was turned off still goes.
            var grantId = await parts.Store.ReleaseAsync(tenantId, runId, functionId);
            if (grantId is null) return;
            await parts.Grants.DeleteAsync(grantId);
            await parts.Audit.WriteAsync(tenantId, "runGrant.release", "service", AuditDetails(runId, functionId, request.Pod), cancellationToken);
        }

        private void RequireOn()
        {
            if (!_options.Enabled) throw FunctionAppException.Unavailable(Off);
        }

        private static (string RunId, string FunctionId) RequireRun(string? runId, string? functionId)
        {
            if (!Matches(RunIdPattern(), runId)) throw FunctionAppException.BadRequest("runId must be 1 to 64 letters, digits or '-'.");
            if (!Matches(FunctionIdPattern(), functionId)) throw FunctionAppException.BadRequest("functionId is not a function id.");
            return (runId!, functionId!);
        }

        private static bool Matches(Regex pattern, string? value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            try
            {
                return pattern.IsMatch(value);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        private static Dictionary<string, string> AuditDetails(string runId, string functionId, string? pod)
        {
            var details = new Dictionary<string, string> { [RunIdKey] = runId, [FunctionIdKey] = functionId };
            if (!string.IsNullOrEmpty(pod) && pod.Length <= 253) details["pod"] = pod;
            return details;
        }

        private FunctionAppException HoldRefusal(RunGrantHoldOutcome outcome, string tenantId)
        {
            if (outcome == RunGrantHoldOutcome.AlreadyHeld) return FunctionAppException.Conflict("This run already holds a grant.");
            logger.LogWarning("security: run grant refused for tenant {TenantId}: {Outcome}", tenantId, outcome);
            return new FunctionAppException(429, FunctionAppCodes.RateLimited, outcome == RunGrantHoldOutcome.UserFull
                ? "This user holds too many live run grants."
                : "This project holds too many live run grants.");
        }

        private static FunctionAppException TakeRefusal(RunGrantTakeOutcome outcome) => outcome switch
        {
            RunGrantTakeOutcome.AttemptUsed => FunctionAppException.Conflict("This attempt (or a later one) already got its token."),
            RunGrantTakeOutcome.OverMaxAttempts => FunctionAppException.Conflict("The run grant has no attempts left."),
            _ => FunctionAppException.NotFound("No live run grant for this run."),
        };
    }
}
