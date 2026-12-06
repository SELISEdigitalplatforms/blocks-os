using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Logins;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Functions.DomainService.TenantApp.RunGrants
{
    /// <summary>One function an Action starts that asked for a grant (setting <c>actionGrantAttempts</c>).</summary>
    public sealed record ActionGrantTarget(string FunctionId, int MaxAttempts);

    /// <summary>
    /// Who sent the Action: the message's Blocks context and the Genesis delegation grant the message carried (both read
    /// by Genesis from the message; the grant id is a bearer credential, never logged).
    /// </summary>
    public sealed record ActionGrantSender(BlocksContext? Context, string? HeldGrantId);

    /// <summary>
    /// The run id the pod's code uses for the run an Action starts (the migrated run id): a GUID made from the event id
    /// and the function id, so the same event and function always give the same id and two functions never share one.
    /// Same text and bytes as the migration shim's <c>guidOf("event\n" + eventId + "\n" + functionId)</c>.
    /// </summary>
    public static partial class ActionRunIds
    {
        [GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-5[0-9a-fA-F]{3}-[89abAB][0-9a-fA-F]{3}-[0-9a-fA-F]{12}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex Shape();

        /// <summary>
        /// Whether a run id has the shape of these ids (a version 5 GUID). Such ids are kept for the grants OS holds, so a
        /// grant held by code can never take an Action run's id and hand that run another user's token.
        /// </summary>
        public static bool IsReserved(string runId)
        {
            try
            {
                return Shape().IsMatch(runId);
            }
            catch (RegexMatchTimeoutException)
            {
                return true;
            }
        }

        public static string Of(string eventId, string functionId)
        {
            var hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"event\n{eventId}\n{functionId}"))).ToLowerInvariant();
            var variant = ((int.Parse(hex.AsSpan(16, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture) & 3) | 8).ToString("x", CultureInfo.InvariantCulture);
            return $"{hex[..8]}-{hex[8..12]}-5{hex[13..16]}-{variant}{hex[17..20]}-{hex[20..32]}";
        }
    }

    /// <summary>
    /// Run grants for Action runs: the old event runs' delegated token. An Action run has no caller token to hold a grant
    /// with, so OS holds it when it routes the Action, from the message's own delegation grant, as the old event invoke
    /// did. Never throws: an Action is routed with or without a grant (the run then gets no token, as before).
    /// </summary>
    public interface IActionRunGrantService
    {
        /// <summary>Holds one grant per target, bound to the tenant, the run id the pod uses and the function.</summary>
        Task HoldAsync(string tenantId, string eventId, IReadOnlyList<ActionGrantTarget> targets, ActionGrantSender sender, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IActionRunGrantService"/>
    /// <remarks>
    /// Old <c>FunctionDelegationService.CreateGrantAsync</c> in a worker: only an authenticated user of the run's own
    /// tenant; the version material (and an impersonation session) come from the grant the message holds, and only when
    /// it names the same tenant, user and organization (so a client grant, which names no user, gives none). The new grant
    /// lives 2 hours, serves attempts 1 to the target's max once each in rising order, and is counted in the same caps.
    /// IAM checks the user when each token is minted (<see cref="IRunGrantService.TokenAsync"/>).
    /// </remarks>
    public sealed class ActionRunGrantService(
        IOptions<FunctionAppOptions> options,
        RunGrantParts parts,
        ILogger<ActionRunGrantService> logger,
        TimeProvider? clock = null) : IActionRunGrantService
    {
        /// <summary>An Action run has no caller token: attempt 1 gets its token from the grant too.</summary>
        private const int FirstActionAttempt = 1;

        private readonly FunctionAppOptions.RunGrantOptions _options = options.Value.RunGrants;
        private readonly TimeProvider _clock = clock ?? TimeProvider.System;

        public async Task HoldAsync(string tenantId, string eventId, IReadOnlyList<ActionGrantTarget> targets, ActionGrantSender sender, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(targets);
            ArgumentNullException.ThrowIfNull(sender);
            if (!_options.Enabled || targets.Count == 0 || string.IsNullOrEmpty(eventId)) return;

            var source = await SourceAsync(tenantId, sender);
            if (source is null) return;

            foreach (var target in targets)
            {
                await HoldOneAsync(source.Value, eventId, target, cancellationToken);
            }
        }

        /// <summary>The caller and version material to delegate, or null (said why in the log) when there is none.</summary>
        private async Task<(BlocksContext Caller, string TokenVersion, string SecurityStamp)?> SourceAsync(string tenantId, ActionGrantSender sender)
        {
            var caller = sender.Context;
            if (caller is null || !caller.IsAuthenticated || string.IsNullOrWhiteSpace(caller.UserId)
                || !string.Equals(caller.TenantId, tenantId, StringComparison.Ordinal) || !FunctionAppTenantIds.IsValid(tenantId))
            {
                logger.LogDebug("Action of tenant {TenantId} has no signed-in user of the tenant; its runs get no token", tenantId);
                return null;
            }

            DelegationGrantRecord? held;
            try
            {
                held = string.IsNullOrWhiteSpace(sender.HeldGrantId) ? null : await parts.Grants.GetAsync(sender.HeldGrantId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("The delegation grant of an Action of tenant {TenantId} could not be read ({ExceptionType}); its runs get no token", tenantId, ex.GetType().Name); // NOSONAR S6667 — type only: the message may hold request data
                return null;
            }

            if (held is null
                || !string.Equals(held.TenantId, caller.TenantId, StringComparison.Ordinal)
                || !string.Equals(held.UserId, caller.UserId, StringComparison.Ordinal)
                || !string.Equals(held.OrganizationId ?? string.Empty, caller.OrganizationId ?? string.Empty, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(held.TokenVersion) || string.IsNullOrWhiteSpace(held.SecurityStamp))
            {
                logger.LogDebug("Action of tenant {TenantId} holds no delegation grant of its sender; its runs get no token", tenantId);
                return null;
            }

            return (held.IsImpersonated ? WithImpersonationFrom(caller, held) : caller, held.TokenVersion, held.SecurityStamp);
        }

        private async Task HoldOneAsync((BlocksContext Caller, string TokenVersion, string SecurityStamp) source, string eventId, ActionGrantTarget target, CancellationToken cancellationToken)
        {
            var tenantId = source.Caller.TenantId;
            var maxAttempts = Math.Clamp(target.MaxAttempts, FirstActionAttempt, FunctionAppOptions.RunGrantOptions.MaxAttemptsLimit);
            var runId = ActionRunIds.Of(eventId, target.FunctionId);
            var plan = new RunGrantHoldPlan(source.Caller, source.TokenVersion, source.SecurityStamp, runId, target.FunctionId, maxAttempts, FirstActionAttempt);
            RunGrantHoldOutcome outcome;
            try
            {
                (outcome, _) = await RunGrantHolds.HoldAsync(parts, plan, _options, _clock.GetUtcNow());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("No run grant for an Action run of function {FunctionId} in tenant {TenantId} ({ExceptionType}); it gets no token", target.FunctionId, tenantId, ex.GetType().Name); // NOSONAR S6667 — type only: the message may hold request data
                return;
            }

            var details = new Dictionary<string, string>
            {
                ["runId"] = runId,
                ["functionId"] = target.FunctionId,
                ["maxAttempts"] = maxAttempts.ToString(CultureInfo.InvariantCulture),
                ["source"] = "action",
            };
            if (outcome == RunGrantHoldOutcome.AlreadyHeld) return; // a redelivered Action: the first grant serves the run
            if (outcome != RunGrantHoldOutcome.Held)
            {
                details["refused"] = outcome.ToString();
                logger.LogWarning("security: run grant refused for an Action run in tenant {TenantId}: {Outcome}", tenantId, outcome);
            }

            await parts.Audit.WriteAsync(tenantId, "runGrant.hold", source.Caller.UserId, details, cancellationToken);
        }

        /// <summary>
        /// The message context never carries the impersonation session; it comes from the held grant in Redis (old
        /// <c>WithImpersonationFrom</c>). IAM still checks the session is active on every exchange.
        /// </summary>
        private static BlocksContext WithImpersonationFrom(BlocksContext caller, DelegationGrantRecord held)
            => BlocksContext.Create(
                tenantId: caller.TenantId,
                roles: caller.Roles,
                userId: caller.UserId,
                isAuthenticated: caller.IsAuthenticated,
                requestUri: caller.RequestUri,
                organizationId: caller.OrganizationId,
                expireOn: caller.ExpireOn,
                email: caller.Email,
                permissions: caller.Permissions,
                userName: caller.UserName,
                phoneNumber: caller.PhoneNumber,
                displayName: caller.DisplayName,
                oauthToken: caller.OAuthToken,
                originalTenantId: held.OriginalTenantId,
                applicationDomain: caller.ApplicationDomain,
                impersonated: true,
                impersonationSessionId: held.ImpersonationSessionId,
                clientId: caller.ClientId,
                sessionId: caller.SessionId);
    }
}
