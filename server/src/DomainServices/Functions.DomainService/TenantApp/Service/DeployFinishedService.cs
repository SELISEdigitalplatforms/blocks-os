using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Functions.DomainService.TenantApp.Events;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>The service's deploy result (the bus message <see cref="FunctionDeployFinished"/>): build record, lockfile and the commit now live.</summary>
    public interface IDeployFinishedService
    {
        /// <summary>
        /// Idempotent: a repeated delivery changes nothing again, except that a lockfile still missing (its fetch failed
        /// before) is fetched. Throws when the message is refused or the lockfile cannot be fetched, so the bus can redeliver.
        /// </summary>
        Task HandleAsync(FunctionDeployFinished message, CancellationToken cancellationToken = default);
    }

    /// <summary>The stores and the service client the deploy result uses besides the deploy and tenant records.</summary>
    public sealed record DeployFinishedParts(
        IFunctionAppMonitorRepository Monitor, IFunctionAppLockfileRepository Lockfiles, IFunctionAppAuditWriter Audit, IFunctionsServiceClient Service);

    /// <inheritdoc cref="IDeployFinishedService"/>
    public sealed class DeployFinishedService : IDeployFinishedService
    {
        public const int MaxLockfileChars = 5 * 1024 * 1024;
        private const int MaxNodeVersionChars = 32;
        private const int Sha256HexChars = 64;
        private const int LockfileTries = 3;
        private const int RecordTries = 5;
        private const string ErrorStatus = "error";
        private static readonly TimeSpan RetryGap = TimeSpan.FromSeconds(2);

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

        /// <summary>Waits between tries; tests set it to return at once.</summary>
        internal Func<TimeSpan, CancellationToken, Task> Pause { get; set; } = Task.Delay;

        public async Task HandleAsync(FunctionDeployFinished message, CancellationToken cancellationToken = default)
        {
            if (message is null || string.IsNullOrEmpty(message.DeployId) || message.DeployId.Length > 64)
                throw FunctionAppException.BadRequest("deployId is missing.");
            var record = await FindRecordAsync(message.DeployId, cancellationToken);
            if (!string.IsNullOrEmpty(message.TenantId) && message.TenantId != record.TenantId)
            {
                _logger.LogWarning("Deploy result {DeployId} names tenant {Named}, recorded {Recorded}; refused", message.DeployId, message.TenantId, record.TenantId);
                throw FunctionAppException.BadRequest("The tenant does not match the deploy.");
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

            // Also on a repeat: a lockfile whose fetch failed the first time is fetched now.
            if (status == "succeeded" && record.Kind != "rollback") await StoreLockfileAsync(record, message, cancellationToken);
        }

        /// <summary>The deploy record. OS inserts it after the service accepted the deploy, so a very fast result can come first: wait a little.</summary>
        private async Task<FunctionAppDeployEntity> FindRecordAsync(string deployId, CancellationToken cancellationToken)
        {
            for (var attempt = 1; attempt <= RecordTries; attempt++)
            {
                var record = await _deploys.GetAsync(deployId, cancellationToken);
                if (record is not null) return record;
                if (attempt < RecordTries) await Pause(RetryGap, cancellationToken);
            }
            throw FunctionAppException.NotFound("No such deploy.");
        }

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

        /// <summary>Fetches the lockfile the message names when it differs from the stored one, checks its SHA-256 and stores it.</summary>
        private async Task StoreLockfileAsync(FunctionAppDeployEntity record, FunctionDeployFinished message, CancellationToken cancellationToken)
        {
            var expected = message.LockfileSha256?.Trim();
            if (string.IsNullOrEmpty(expected)) return;
            if (expected.Length != Sha256HexChars || !expected.All(Uri.IsHexDigit))
            {
                _logger.LogWarning("Deploy result {DeployId} has a lockfile hash that is not SHA-256 hex; the lockfile is not fetched", record.DeployId);
                return;
            }

            var stored = await _parts.Lockfiles.GetAsync(record.TenantId, cancellationToken);
            if (stored is not null && string.Equals(Sha256Of(stored), expected, StringComparison.OrdinalIgnoreCase)) return;

            var text = await FetchLockfileAsync(record.DeployId, cancellationToken);
            if (!string.Equals(Sha256Of(text), expected, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogError("The lockfile of deploy {DeployId} does not match the hash the service announced; it is not stored", record.DeployId);
                throw FunctionAppException.Conflict("The lockfile does not match its hash.");
            }
            if (text.Length > MaxLockfileChars) throw FunctionAppException.BadRequest("The lockfile is over the size limit.");
            await _parts.Lockfiles.SetAsync(record.TenantId, text, record.BuildId, cancellationToken);
        }

        /// <summary>The service answers 503 while it is down or restarting: tried a few times; any other refusal (a 404) will not heal.</summary>
        private async Task<string> FetchLockfileAsync(string deployId, CancellationToken cancellationToken)
        {
            var path = $"/v1/deploys/{Uri.EscapeDataString(deployId)}/lockfile";
            for (var attempt = 1; attempt < LockfileTries; attempt++)
            {
                try
                {
                    return LockfileText(await _parts.Service.GetTextAsync(path, null, cancellationToken));
                }
                catch (FunctionAppException ex) when (ex.StatusCode == 503)
                {
                    await Pause(RetryGap * attempt, cancellationToken);
                }
            }

            // The last try: its failure goes to the caller.
            return LockfileText(await _parts.Service.GetTextAsync(path, null, cancellationToken));
        }

        /// <summary>The lockfile as the service holds it: its raw text, or the <c>lockfile</c> text of a small JSON wrapper.</summary>
        internal static string LockfileText(string body)
        {
            if (body.AsSpan().TrimStart().StartsWith("{"))
            {
                try
                {
                    using var document = JsonDocument.Parse(body);
                    var root = document.RootElement;
                    if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("lockfileVersion", out _)
                        && root.TryGetProperty("lockfile", out var wrapped) && wrapped.ValueKind == JsonValueKind.String)
                        return wrapped.GetString() ?? string.Empty;
                }
                catch (JsonException)
                {
                    // Not JSON: hashed as it is, and refused by the hash check.
                }
            }
            return body;
        }

        private static string Sha256Of(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        /// <summary>The Node.js version the service reports (e.g. "26.1.0"); anything that does not look like a version is dropped.</summary>
        internal static string? NodeVersionOf(FunctionDeployFinished message)
        {
            var version = message.NodeVersion?.Trim();
            return version is { Length: > 0 and <= MaxNodeVersionChars } && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+') ? version : null;
        }
    }
}
