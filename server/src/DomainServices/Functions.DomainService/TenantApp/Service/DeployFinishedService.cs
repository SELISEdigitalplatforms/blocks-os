using Functions.DomainService.TenantApp.Access;
using Functions.DomainService.TenantApp.Events;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>The service's deploy result (the bus message <see cref="FunctionDeployFinished"/>): build record, lockfile and the commit now live.</summary>
    public interface IDeployFinishedService
    {
        /// <summary>
        /// Works from the message alone (the deploy may have started from the console or a database request) and is
        /// idempotent by deploy id: a repeated delivery changes nothing again, except that a lockfile still missing is read
        /// again. Genesis does not redeliver a message whose consumer threw (it dead-letters it), so a message that can never
        /// be applied is logged and dropped, and a lockfile row that is late is waited for here (about 15 s).
        /// </summary>
        Task HandleAsync(FunctionDeployFinished message, CancellationToken cancellationToken = default);
    }

    /// <summary>The stores the deploy result uses besides the deploy and tenant records.</summary>
    /// <param name="Permissions">Archives function permissions the live version no longer uses; null = none (tests).</param>
    public sealed record DeployFinishedParts(
        IFunctionAppMonitorRepository Monitor, IDeployLockfileService Lockfile, IFunctionAppAuditWriter Audit,
        IFunctionPermissionService? Permissions = null);

    /// <inheritdoc cref="IDeployFinishedService"/>
    public sealed class DeployFinishedService : IDeployFinishedService
    {
        public const int MaxLockfileChars = 5 * 1024 * 1024;
        private const int MaxNodeVersionChars = 32;
        private const int MaxIdChars = 128;
        private const int Sha256HexChars = 64;
        private const int LockfileTries = 6;
        private const string ErrorStatus = "error";
        private const string Rollback = "rollback";

        private readonly IFunctionAppDeployRepository _deploys;
        private readonly IFunctionAppTenantRepository _tenants;
        private readonly DeployFinishedParts _parts;
        private readonly ILogger<DeployFinishedService> _logger;

        public DeployFinishedService(IFunctionAppDeployRepository deploys, IFunctionAppTenantRepository tenants, DeployFinishedParts parts, ILogger<DeployFinishedService> logger)
        {
            _deploys = deploys;
            _tenants = tenants;
            _parts = parts;
            _logger = logger;
        }

        public async Task HandleAsync(FunctionDeployFinished message, CancellationToken cancellationToken = default)
        {
            if (message is null || !IsId(message.DeployId, 64) || !FunctionAppTenantIds.IsValid(message.TenantId))
            {
                _logger.LogWarning("Deploy result without a valid deploy id or tenant; dropped");
                return;
            }
            var record = await _deploys.EnsureAsync(RecordOf(message), cancellationToken);
            if (record.TenantId != message.TenantId)
            {
                _logger.LogWarning("Deploy result {DeployId} names tenant {Named}, recorded {Recorded}; dropped", message.DeployId, message.TenantId, record.TenantId);
                return;
            }

            var status = string.IsNullOrEmpty(message.Status) ? "failed" : message.Status;
            var first = await _deploys.FinishAsync(message.DeployId, status, message.Stage ?? "done", message.ErrorCode, NodeVersionOf(message), cancellationToken);
            if (first)
            {
                await StoreBuildAsync(record, message, cancellationToken);
                if (status == "succeeded") await ApplySuccessAsync(record, cancellationToken);
                await _parts.Audit.WriteAsync(record.TenantId, $"{record.Kind}.finished", record.RequestedBy,
                    new Dictionary<string, string> { ["deployId"] = message.DeployId, ["status"] = status, [ErrorStatus] = message.ErrorCode ?? string.Empty }, cancellationToken);
            }

            // Also on a repeat (idempotent): a failure here throws, so the bus redelivers and this runs again.
            if (status == "succeeded" && _parts.Permissions is not null) await _parts.Permissions.ReconcileAsync(record.TenantId, record.RequestedBy, cancellationToken);

            // Also on a repeat: a lockfile whose row was not there the first time is read now.
            if (status == "succeeded" && record.Kind != Rollback) await StoreLockfileAsync(record, message, cancellationToken);
        }

        /// <summary>The OS record of the deploy (idempotency and the audit actor), made from the message when OS has none.</summary>
        private static FunctionAppDeployEntity RecordOf(FunctionDeployFinished message) => new()
        {
            DeployId = message.DeployId,
            TenantId = message.TenantId,
            Kind = message.Kind == Rollback ? Rollback : "deploy",
            CommitId = message.Kind == Rollback || !IsId(message.CommitId, MaxIdChars) ? null : message.CommitId,
            BuildId = IsId(message.Build?.BuildId, MaxIdChars) ? message.Build!.BuildId : null,
            RequestedBy = IsId(message.RequestedBy, 256) ? message.RequestedBy : null,
            RequestedAt = message.RequestedAt?.ToUniversalTime() ?? DateTime.UtcNow,
        };

        private static bool IsId(string? value, int max) => !string.IsNullOrEmpty(value) && value.Length <= max;

        private async Task ApplySuccessAsync(FunctionAppDeployEntity record, CancellationToken cancellationToken)
        {
            if (record.Kind == "rollback")
            {
                await _tenants.SwapToPreviousAsync(record.TenantId, cancellationToken);
                return;
            }
            if (!string.IsNullOrEmpty(record.CommitId)) await _tenants.SetDeployedAsync(record.TenantId, record.CommitId, cancellationToken);
        }

        private async Task StoreBuildAsync(FunctionAppDeployEntity record, FunctionDeployFinished message, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(record.BuildId)) return;
            var build = message.Build;
            var now = DateTime.UtcNow;
            await _parts.Monitor.UpsertBuildAsync(record.TenantId, new FunctionAppBuildEntity
            {
                Id = record.BuildId,
                TenantId = record.TenantId,
                DeployId = record.DeployId,
                CommitId = record.CommitId,
                Status = string.IsNullOrEmpty(build?.Status) ? ErrorStatus : build.Status,
                Stage = build?.Stage,
                Hash = build?.Hash,
                ImageDigest = build?.ImageDigest,
                ErrorCount = Math.Max(0, build?.ErrorCount ?? 0),
                WarningCount = Math.Max(0, build?.WarningCount ?? 0),
                StartedAt = record.RequestedAt,
                FinishedAt = now,
                ReceivedAt = now,
            }, cancellationToken);
        }

        /// <summary>
        /// Reads the lockfile the message names (when it differs from the stored one) from the Function BE's row, waiting a
        /// little for a late row. A row still missing, one that does not match or one that is not a lockfile is logged and
        /// skipped: the deploy stands, the next build installs without that pin, and the next deploy stores a newer lockfile.
        /// </summary>
        private async Task StoreLockfileAsync(FunctionAppDeployEntity record, FunctionDeployFinished message, CancellationToken cancellationToken)
        {
            var expected = message.LockfileSha256?.Trim();
            if (string.IsNullOrEmpty(expected)) return;
            if (expected.Length != Sha256HexChars || !expected.All(Uri.IsHexDigit))
            {
                _logger.LogWarning("Deploy result {DeployId} has a lockfile hash that is not SHA-256 hex; the lockfile is not read", record.DeployId);
                return;
            }

            try
            {
                await _parts.Lockfile.StoreAsync(record.TenantId, record.DeployId, record.BuildId, expected, LockfileTries, cancellationToken);
            }
            catch (FunctionAppException ex) when (ex.StatusCode is 400 or 404 or 409)
            {
                _logger.LogWarning("The lockfile of deploy {DeployId} was not stored: {Reason}", record.DeployId, ex.Message);
            }
        }

        /// <summary>The Node.js version the service reports (e.g. "26.1.0"); anything that does not look like a version is dropped.</summary>
        internal static string? NodeVersionOf(FunctionDeployFinished message)
        {
            var version = message.NodeVersion?.Trim();
            return version is { Length: > 0 and <= MaxNodeVersionChars } && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+') ? version : null;
        }
    }
}
