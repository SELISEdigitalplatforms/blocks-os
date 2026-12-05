using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>Checks the bearer tokens the blocks-functions service sends to OS (deploy callback, monitor batches).</summary>
    public interface IServiceCallerAuthenticator
    {
        void RequireCallback(string? bearerToken);
        void RequireMonitor(string? bearerToken);
    }

    /// <summary>The service's deploy result (DeployCallback): build record, lockfile and the commit now live.</summary>
    public interface IDeployCallbackService
    {
        Task HandleAsync(string? bearerToken, JsonElement body, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IServiceCallerAuthenticator"/>
    public sealed class ServiceCallerAuthenticator(IOptions<FunctionAppOptions> options) : IServiceCallerAuthenticator
    {
        private readonly FunctionAppOptions.ServiceOptions _options = options.Value.Service;

        public void RequireCallback(string? bearerToken) => Require(bearerToken, _options.CallbackToken);

        public void RequireMonitor(string? bearerToken)
            => Require(bearerToken, string.IsNullOrEmpty(_options.MonitorToken) ? _options.CallbackToken : _options.MonitorToken);

        /// <summary>Constant-time compare of the hashes; an unset expected token refuses everyone.</summary>
        private static void Require(string? given, string expected)
        {
            if (string.IsNullOrEmpty(given) || string.IsNullOrEmpty(expected)) throw FunctionAppException.Unauthorized();
            var a = SHA256.HashData(Encoding.UTF8.GetBytes(given));
            var b = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
            if (!CryptographicOperations.FixedTimeEquals(a, b)) throw FunctionAppException.Unauthorized();
        }
    }

    /// <inheritdoc cref="IDeployCallbackService"/>
    public sealed class DeployCallbackService : IDeployCallbackService
    {
        public const int MaxLockfileChars = 5 * 1024 * 1024;
        public const int MaxReportChars = 1024 * 1024;
        public const int MaxLogChars = 1024 * 1024;
        public const int MaxSbomChars = 2 * 1024 * 1024;
        private const int MaxNodeVersionChars = 32;
        private const string StatusField = "status";
        private const string ErrorStatus = "error";

        private readonly IServiceCallerAuthenticator _auth;
        private readonly IFunctionAppDeployRepository _deploys;
        private readonly IFunctionAppTenantRepository _tenants;
        private readonly DeployCallbackStores _stores;
        private readonly ILogger<DeployCallbackService> _logger;

        public DeployCallbackService(IServiceCallerAuthenticator auth, IFunctionAppDeployRepository deploys, IFunctionAppTenantRepository tenants,
            DeployCallbackStores stores, ILogger<DeployCallbackService> logger)
        {
            _auth = auth;
            _deploys = deploys;
            _tenants = tenants;
            _stores = stores;
            _logger = logger;
        }

        public async Task HandleAsync(string? bearerToken, JsonElement body, CancellationToken cancellationToken = default)
        {
            _auth.RequireCallback(bearerToken);
            if (body.ValueKind != JsonValueKind.Object) throw FunctionAppException.BadRequest("The callback body is a deploy record.");
            var deployId = Text(body, "deployId") ?? throw FunctionAppException.BadRequest("deployId is missing.");
            var record = await _deploys.GetAsync(deployId, cancellationToken) ?? throw FunctionAppException.NotFound("No such deploy.");
            if (Text(body, "tenantId") is { } named && named != record.TenantId)
            {
                _logger.LogWarning("Deploy callback {DeployId} names tenant {Named}, recorded {Recorded}; refused", deployId, named, record.TenantId);
                throw FunctionAppException.BadRequest("The tenant does not match the deploy.");
            }

            var status = Text(body, StatusField) ?? "failed";
            var errorCode = body.TryGetProperty(ErrorStatus, out var error) ? Text(error, "code") : null;
            if (!await _deploys.FinishAsync(deployId, status, Text(body, "stage") ?? "done", errorCode, NodeVersionOf(body), cancellationToken)) return;

            await StoreBuildAsync(record, body, cancellationToken);
            if (status == "succeeded") await ApplySuccessAsync(record, body, cancellationToken);
            await _stores.Audit.WriteAsync(record.TenantId, $"{record.Kind}.finished", record.RequestedBy,
                new Dictionary<string, string> { ["deployId"] = deployId, [StatusField] = status, [ErrorStatus] = errorCode ?? string.Empty }, cancellationToken);
        }

        private async Task ApplySuccessAsync(FunctionAppDeployEntity record, JsonElement body, CancellationToken cancellationToken)
        {
            if (record.Kind == "rollback")
            {
                await _tenants.SwapToPreviousAsync(record.TenantId, cancellationToken);
                return;
            }
            if (!string.IsNullOrEmpty(record.CommitId)) await _tenants.SetDeployedAsync(record.TenantId, record.CommitId, cancellationToken);
            if (Text(body, "lockfile") is { Length: > 0 and <= MaxLockfileChars } lockfile)
                await _stores.Lockfiles.SetAsync(record.TenantId, lockfile, record.BuildId, cancellationToken);
        }

        private async Task StoreBuildAsync(FunctionAppDeployEntity record, JsonElement body, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(record.BuildId)) return;
            var hasReport = body.TryGetProperty("report", out var report) && report.ValueKind == JsonValueKind.Object;
            var reportJson = hasReport ? report.GetRawText() : null;
            var now = DateTime.UtcNow;
            await _stores.Monitor.UpsertBuildAsync(record.TenantId, new FunctionAppBuildEntity
            {
                Id = record.BuildId,
                TenantId = record.TenantId,
                DeployId = record.DeployId,
                CommitId = record.CommitId,
                Status = hasReport ? Text(report, StatusField) ?? ErrorStatus : ErrorStatus,
                Stage = hasReport ? Text(report, "stage") : null,
                Hash = hasReport ? Text(report, "hash") : null,
                ImageDigest = hasReport ? Text(report, "imageDigest") : null,
                ErrorCount = hasReport ? Count(report, "errors") : 0,
                WarningCount = hasReport ? Count(report, "warnings") : 0,
                ReportJson = reportJson is { Length: <= MaxReportChars } ? reportJson : null,
                Log = LogOf(body),
                SbomJson = SbomOf(body),
                StartedAt = record.RequestedAt,
                FinishedAt = now,
                ReceivedAt = now,
            }, cancellationToken);
        }

        /// <summary>The Node.js version the service reports (e.g. "26.1.0"); anything that does not look like a version is dropped.</summary>
        internal static string? NodeVersionOf(JsonElement body)
        {
            var version = Text(body, "nodeVersion")?.Trim();
            return version is { Length: > 0 and <= MaxNodeVersionChars } && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+') ? version : null;
        }

        /// <summary>The build log, cut to its last <see cref="MaxLogChars"/> characters (the end says why it failed).</summary>
        internal static string? LogOf(JsonElement body)
        {
            var log = Text(body, "log");
            if (string.IsNullOrEmpty(log)) return null;
            return log.Length <= MaxLogChars ? log : log[^MaxLogChars..];
        }

        /// <summary>The SBOM as JSON text (sent as an object or as text); one over the limit is not kept.</summary>
        internal static string? SbomOf(JsonElement body)
        {
            if (!body.TryGetProperty("sbom", out var sbom)) return null;
            var text = sbom.ValueKind switch
            {
                JsonValueKind.Object => sbom.GetRawText(),
                JsonValueKind.String => sbom.GetString(),
                _ => null,
            };
            return text is { Length: > 0 and <= MaxSbomChars } ? text : null;
        }

        private static string? Text(JsonElement element, string name)
            => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static int Count(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.GetArrayLength() : 0;
    }

    /// <summary>The stores the deploy callback writes besides the deploy record (one parameter instead of three).</summary>
    public sealed record DeployCallbackStores(IFunctionAppMonitorRepository Monitor, IFunctionAppLockfileRepository Lockfiles, IFunctionAppAuditWriter Audit);
}
