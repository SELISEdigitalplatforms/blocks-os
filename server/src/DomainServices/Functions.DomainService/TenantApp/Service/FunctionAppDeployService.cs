using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>
    /// Deploy and control of a tenant's Function App through the blocks-functions service. Always the caller's own
    /// tenant: a deploy id of another tenant answers 404.
    /// </summary>
    public interface IFunctionAppDeployService
    {
        Task<FunctionAppDeployEntity> DeployAsync(string tenantId, string? userId, string commitId, JsonElement? plan, CancellationToken cancellationToken = default);
        Task<FunctionAppDeployEntity> RollbackAsync(string tenantId, string? userId, CancellationToken cancellationToken = default);
        /// <summary>Newest first, each with its build result (status, counts, first errors) when the build reported.</summary>
        Task<(IReadOnlyList<FunctionAppDeployListItem> Items, long Total)> ListAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
        Task<JsonElement?> GetDeployAsync(string tenantId, string? userId, string deployId, CancellationToken cancellationToken = default);
        Task<FunctionsServiceStream> OpenDeployEventsAsync(string tenantId, string? userId, string deployId, CancellationToken cancellationToken = default);
        Task PauseAsync(string tenantId, string? userId, CancellationToken cancellationToken = default);
        Task ResumeAsync(string tenantId, string? userId, CancellationToken cancellationToken = default);
        Task<JsonElement?> SetPlanAsync(string tenantId, string? userId, JsonElement plan, CancellationToken cancellationToken = default);
        Task<JsonElement?> GetStatusAsync(string tenantId, string? userId, CancellationToken cancellationToken = default);
        Task<JsonElement?> GetLiveAsync(string tenantId, string? userId, CancellationToken cancellationToken = default);
        Task<FunctionsServiceStream> OpenLiveStreamAsync(string tenantId, string? userId, CancellationToken cancellationToken = default);
        Task<JsonElement?> GetRunLogTailAsync(string tenantId, string? userId, string requestId, long after, CancellationToken cancellationToken = default);
        /// <summary>Live log lines of one function, relayed as they come (only while the caller watches).</summary>
        Task<FunctionsServiceStream> OpenFunctionLogStreamAsync(string tenantId, string? userId, string functionId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppDeployService"/>
    public sealed partial class FunctionAppDeployService : IFunctionAppDeployService
    {
        private readonly IFunctionsServiceClient _service;
        private readonly IBuildRequestComposer _composer;
        private readonly IFunctionAppDeployRepository _deploys;
        private readonly ITenantLoginService _logins;
        private readonly IFunctionAppMonitorQueryRepository _builds;

        public FunctionAppDeployService(IFunctionsServiceClient service, IBuildRequestComposer composer, IFunctionAppDeployRepository deploys, ITenantLoginService logins, IFunctionAppMonitorQueryRepository builds)
        {
            _builds = builds;
            _service = service;
            _composer = composer;
            _deploys = deploys;
            _logins = logins;
        }

        [GeneratedRegex("^[\\w.-]{1,128}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex RequestIdPattern();

        public async Task<FunctionAppDeployEntity> DeployAsync(string tenantId, string? userId, string commitId, JsonElement? plan, CancellationToken cancellationToken = default)
        {
            await RequireLoginsAsync(tenantId, cancellationToken);
            if (string.IsNullOrEmpty(commitId)) throw FunctionAppException.BadRequest("commitId is required.");
            var buildId = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();
            var body = await _composer.ComposeAsync(tenantId, commitId, buildId, cancellationToken);
            if (plan is { ValueKind: JsonValueKind.Object } given) body["plan"] = System.Text.Json.Nodes.JsonNode.Parse(given.GetRawText());

            var accepted = await _service.SendAsync(HttpMethod.Post, $"{TenantPath(tenantId)}/deploys", body, userId, cancellationToken);
            return await RecordAsync(tenantId, userId, "deploy", DeployIdOf(accepted), commitId, buildId, cancellationToken);
        }

        public async Task<FunctionAppDeployEntity> RollbackAsync(string tenantId, string? userId, CancellationToken cancellationToken = default)
        {
            await RequireLoginsAsync(tenantId, cancellationToken);
            var accepted = await _service.SendAsync(HttpMethod.Post, $"{TenantPath(tenantId)}/rollback", null, userId, cancellationToken);
            return await RecordAsync(tenantId, userId, "rollback", DeployIdOf(accepted), null, null, cancellationToken);
        }

        public async Task<(IReadOnlyList<FunctionAppDeployListItem> Items, long Total)> ListAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
        {
            var (deploys, total) = await _deploys.GetPageAsync(tenantId, Math.Max(0, page), Math.Clamp(size <= 0 ? 20 : size, 1, 100), cancellationToken);
            var builds = await _builds.GetBuildsOfDeploysAsync(tenantId, [.. deploys.Select(d => d.DeployId)], cancellationToken);
            var byDeploy = builds.GroupBy(b => b.DeployId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            return ([.. deploys.Select(d => FunctionAppDeployListItem.Of(d, byDeploy.GetValueOrDefault(d.DeployId)))], total);
        }

        public async Task<JsonElement?> GetDeployAsync(string tenantId, string? userId, string deployId, CancellationToken cancellationToken = default)
        {
            await RequireOwnDeployAsync(tenantId, deployId, cancellationToken);
            return await _service.SendAsync(HttpMethod.Get, $"/v1/deploys/{Uri.EscapeDataString(deployId)}", null, userId, cancellationToken);
        }

        public async Task<FunctionsServiceStream> OpenDeployEventsAsync(string tenantId, string? userId, string deployId, CancellationToken cancellationToken = default)
        {
            await RequireOwnDeployAsync(tenantId, deployId, cancellationToken);
            return await _service.OpenStreamAsync($"/v1/deploys/{Uri.EscapeDataString(deployId)}/events", userId, cancellationToken);
        }

        public Task PauseAsync(string tenantId, string? userId, CancellationToken cancellationToken = default)
            => _service.SendAsync(HttpMethod.Post, $"{TenantPath(tenantId)}/pause", null, userId, cancellationToken);

        public Task ResumeAsync(string tenantId, string? userId, CancellationToken cancellationToken = default)
            => _service.SendAsync(HttpMethod.Post, $"{TenantPath(tenantId)}/resume", null, userId, cancellationToken);

        public Task<JsonElement?> SetPlanAsync(string tenantId, string? userId, JsonElement plan, CancellationToken cancellationToken = default)
        {
            if (plan.ValueKind != JsonValueKind.Object) throw FunctionAppException.BadRequest("The plan is an object { plan, maxPods?, size? }.");
            return _service.SendAsync(HttpMethod.Put, $"{TenantPath(tenantId)}/plan", plan, userId, cancellationToken);
        }

        public Task<JsonElement?> GetStatusAsync(string tenantId, string? userId, CancellationToken cancellationToken = default)
            => _service.SendAsync(HttpMethod.Get, $"{TenantPath(tenantId)}/status", null, userId, cancellationToken);

        public Task<JsonElement?> GetLiveAsync(string tenantId, string? userId, CancellationToken cancellationToken = default)
            => _service.SendAsync(HttpMethod.Get, $"{TenantPath(tenantId)}/live", null, userId, cancellationToken);

        public Task<FunctionsServiceStream> OpenLiveStreamAsync(string tenantId, string? userId, CancellationToken cancellationToken = default)
            => _service.OpenStreamAsync($"{TenantPath(tenantId)}/live/stream", userId, cancellationToken);

        public Task<FunctionsServiceStream> OpenFunctionLogStreamAsync(string tenantId, string? userId, string functionId, CancellationToken cancellationToken = default)
        {
            if (!WorkspacePathRules.IsFunctionId(functionId)) throw FunctionAppException.BadRequest("functionId is not valid.");
            return _service.OpenStreamAsync($"{TenantPath(tenantId)}/functions/{Uri.EscapeDataString(functionId)}/logs/stream", userId, cancellationToken);
        }

        public Task<JsonElement?> GetRunLogTailAsync(string tenantId, string? userId, string requestId, long after, CancellationToken cancellationToken = default)
        {
            if (!IsRequestId(requestId)) throw FunctionAppException.BadRequest("requestId is not valid.");
            var path = $"{TenantPath(tenantId)}/runs/{Uri.EscapeDataString(requestId)}/logs?after={Math.Max(0, after).ToString(CultureInfo.InvariantCulture)}";
            return _service.SendAsync(HttpMethod.Get, path, null, userId, cancellationToken);
        }

        private async Task<FunctionAppDeployEntity> RecordAsync(string tenantId, string? userId, string kind, string deployId, string? commitId, string? buildId, CancellationToken cancellationToken)
        {
            var record = new FunctionAppDeployEntity
            {
                DeployId = deployId, TenantId = tenantId, Kind = kind, CommitId = commitId, BuildId = buildId,
                RequestedBy = userId, RequestedAt = DateTime.UtcNow,
            };
            await _deploys.InsertAsync(record, cancellationToken);
            return record;
        }

        /// <summary>The pods cannot start without the tenant logins, so they are issued (once) before a deploy or rollback.</summary>
        private async Task RequireLoginsAsync(string tenantId, CancellationToken cancellationToken)
        {
            FunctionAppTenantIds.Require(tenantId);
            await _logins.GetOrIssueAsync(tenantId, cancellationToken);
        }

        private async Task RequireOwnDeployAsync(string tenantId, string deployId, CancellationToken cancellationToken)
        {
            var record = string.IsNullOrEmpty(deployId) || deployId.Length > 64 ? null : await _deploys.GetAsync(deployId, cancellationToken);
            if (record is null || record.TenantId != tenantId) throw FunctionAppException.NotFound("No such deploy.");
        }

        private static string TenantPath(string tenantId)
        {
            FunctionAppTenantIds.Require(tenantId);
            return $"/v1/tenants/{Uri.EscapeDataString(tenantId)}";
        }

        private static string DeployIdOf(JsonElement? accepted)
            => accepted is { ValueKind: JsonValueKind.Object } body && body.TryGetProperty("deployId", out var id) && id.GetString() is { Length: > 0 and <= 64 } value
                ? value
                : throw new FunctionAppException(503, FunctionAppCodes.ServiceError, "The function app service gave no deploy id.");

        private static bool IsRequestId(string? requestId)
        {
            if (string.IsNullOrEmpty(requestId)) return false;
            try
            {
                return RequestIdPattern().IsMatch(requestId);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
