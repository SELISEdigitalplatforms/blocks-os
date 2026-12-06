using System.Text.RegularExpressions;
using Functions.DomainService.TenantApp.Access;
using Functions.DomainService.TenantApp.Audit;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>
    /// What the console sends when a deploy or rollback succeeded (it read the deploy from the Function BE): the deploy id,
    /// its kind, the commit now live (for a rollback: the commit of the build it returned to) and, for a deploy, the
    /// build's lockfile text exactly as the Function BE returned it.
    /// </summary>
    public sealed record RecordLiveRequest(string? DeployId, string? Kind, string? CommitId, string? Lockfile);

    /// <summary>Records the result of a successful deploy in OS: the live commit, the lockfile of the next build, permissions.</summary>
    public interface IDeployResultService
    {
        /// <summary>
        /// Checks the request, records the live commit once per deploy id (a repeat changes nothing), stores the lockfile
        /// (deploy only) and reconciles the function permissions (also on a repeat: both are idempotent). 400 for a bad
        /// request, 404 for an unknown commit.
        /// </summary>
        Task<FunctionAppSettingsView> RecordLiveAsync(string tenantId, RecordLiveRequest request, string? actor, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IDeployResultService"/>
    public sealed partial class DeployResultService(
        IFunctionAppTenantRepository tenants, IWorkspaceCommitRepository commits, IFunctionAppLockfileRepository lockfiles,
        IFunctionPermissionService permissions, IFunctionAppAuditWriter audit) : IDeployResultService
    {
        public const string DeployKind = "deploy";
        public const string RollbackKind = "rollback";
        private const int MaxCommitIdChars = 128;

        /// <summary>The Function BE's deploy id (service-api.yaml <c>DeployId</c>).</summary>
        [GeneratedRegex("^d[a-f0-9]{20}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex DeployIdPattern();

        public async Task<FunctionAppSettingsView> RecordLiveAsync(string tenantId, RecordLiveRequest request, string? actor, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            ArgumentNullException.ThrowIfNull(request);
            if (Problem(request) is { } problem) throw FunctionAppException.BadRequest(problem);
            if (await commits.GetAsync(tenantId, request.CommitId!, cancellationToken) is null)
                throw FunctionAppException.NotFound("No such saved version.");

            var change = await tenants.RecordLiveAsync(tenantId, request.DeployId!, request.CommitId!, actor, cancellationToken);
            if (request.Lockfile is not null) await lockfiles.SetAsync(tenantId, request.Lockfile, null, cancellationToken);
            await permissions.ReconcileAsync(tenantId, actor, cancellationToken);
            if (change.Changed)
            {
                await audit.WriteAsync(tenantId, $"{request.Kind}.live", actor, new Dictionary<string, string>
                {
                    ["deployId"] = request.DeployId!,
                    ["commitId"] = request.CommitId!,
                    ["lockfile"] = (request.Lockfile is not null).ToString(),
                }, cancellationToken);
            }
            return FunctionAppSettingsService.View(change.Tenant);
        }

        /// <summary>Why the request cannot be recorded, or null.</summary>
        internal static string? Problem(RecordLiveRequest request)
        {
            if (!IsDeployId(request.DeployId)) return "deployId is the Function BE deploy id (d + 20 hex characters).";
            if (request.Kind is not (DeployKind or RollbackKind)) return "kind is deploy or rollback.";
            if (request.CommitId is not { Length: > 0 and <= MaxCommitIdChars }) return $"commitId (the commit now live) is 1 to {MaxCommitIdChars} characters.";
            if (request.Lockfile is null) return null;
            if (request.Kind != DeployKind) return "Only a deploy carries a lockfile.";
            return FunctionAppLockfileService.LockfileProblem(request.Lockfile);
        }

        private static bool IsDeployId(string? value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            try
            {
                return DeployIdPattern().IsMatch(value);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
