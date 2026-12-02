using System.Text.RegularExpressions;
using Functions.DomainService.Services;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>
    /// The OS runtime API for the tenant pods (os-runtime.yaml). Every answer is about the one tenant the token
    /// belongs to; a tenant that is not on pods is refused like a bad token (nothing is said about why).
    /// </summary>
    public interface IFunctionRuntimeService
    {
        Task<BootstrapResponse> BootstrapAsync(string? startToken, CancellationToken cancellationToken = default);
        Task<SessionRefreshResponse> RefreshAsync(string? sessionToken, CancellationToken cancellationToken = default);
        Task<SecretResponse> GetSecretAsync(string? sessionToken, string name, CancellationToken cancellationToken = default);
        Task<WorkflowStartResponse> StartWorkflowAsync(string? sessionToken, string workflowId, WorkflowStartRequest request, CancellationToken cancellationToken = default);

        /// <summary>The tenant of a session token (monitor batches); 401 / 429 as for the other calls.</summary>
        Task<string> AuthenticateAsync(string? sessionToken, int perMinute, string purpose, CancellationToken cancellationToken = default);
    }

    /// <summary>The parts <see cref="FunctionRuntimeService"/> uses besides its stores (one parameter instead of five).</summary>
    public sealed record FunctionRuntimeParts(
        IStartTokenValidator StartTokens,
        IRuntimeSessionStore Sessions,
        IRuntimeRateLimiter RateLimiter,
        IBootstrapComposer Composer,
        IFunctionAppWorkflowStarter Workflows);

    /// <inheritdoc cref="IFunctionRuntimeService"/>
    public sealed partial class FunctionRuntimeService : IFunctionRuntimeService
    {
        private const string CallsPurpose = "calls";
        private const string NoSuchSecret = "No such secret for this project.";
        private readonly FunctionRuntimeParts _parts;
        private readonly IFunctionAppTenantRepository _tenants;
        private readonly ISecretResolver _secrets;
        private readonly IFunctionAppAuditWriter _audit;
        private readonly FunctionAppOptions.RuntimeOptions _options;
        private readonly ILogger<FunctionRuntimeService> _logger;

        public FunctionRuntimeService(
            FunctionRuntimeParts parts, IFunctionAppTenantRepository tenants, ISecretResolver secrets,
            IFunctionAppAuditWriter audit, IOptions<FunctionAppOptions> options, ILogger<FunctionRuntimeService> logger)
        {
            _parts = parts;
            _tenants = tenants;
            _secrets = secrets;
            _audit = audit;
            _options = options.Value.Runtime;
            _logger = logger;
        }

        [GeneratedRegex("^[A-Za-z0-9._-]{1,128}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex NamePattern();

        public async Task<BootstrapResponse> BootstrapAsync(string? startToken, CancellationToken cancellationToken = default)
        {
            var kubernetesNamespace = await _parts.StartTokens.ValidateAsync(startToken ?? string.Empty, cancellationToken)
                ?? throw FunctionAppException.Unauthorized();
            if (!_parts.RateLimiter.TryAcquire("bootstrap:" + kubernetesNamespace, _options.BootstrapPerMinute))
                throw FunctionAppException.RateLimited();

            var tenant = await _tenants.GetByNamespaceAsync(kubernetesNamespace, cancellationToken);
            if (tenant is null || tenant.Runtime != FunctionAppConstants.RuntimePods || !FunctionAppTenantIds.IsValid(tenant.TenantId))
            {
                _logger.LogWarning("Function app bootstrap refused for namespace {Namespace}: no tenant on pods", kubernetesNamespace);
                throw FunctionAppException.Unauthorized();
            }

            var session = await _parts.Sessions.IssueAsync(tenant.TenantId, cancellationToken);
            var response = await _parts.Composer.ComposeAsync(tenant, session, cancellationToken);
            await _audit.WriteAsync(tenant.TenantId, "runtime.bootstrap", null,
                new Dictionary<string, string> { ["namespace"] = kubernetesNamespace, ["version"] = tenant.Version.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                cancellationToken);
            return response;
        }

        public async Task<SessionRefreshResponse> RefreshAsync(string? sessionToken, CancellationToken cancellationToken = default)
        {
            var tenantId = await AuthenticateAsync(sessionToken, _options.CallsPerMinute, CallsPurpose, cancellationToken);
            var session = await _parts.Sessions.IssueAsync(tenantId, cancellationToken);
            return new SessionRefreshResponse { SessionToken = session.Token, ExpiresAt = session.ExpiresAt };
        }

        public async Task<SecretResponse> GetSecretAsync(string? sessionToken, string name, CancellationToken cancellationToken = default)
        {
            var tenantId = await AuthenticateAsync(sessionToken, _options.CallsPerMinute, CallsPurpose, cancellationToken);
            if (!IsName(name)) throw FunctionAppException.BadRequest("The secret name is not valid.");

            var tenant = await _tenants.GetAsync(tenantId, cancellationToken);
            if (tenant is null || !tenant.SecretNames.Contains(name, StringComparer.Ordinal))
                throw FunctionAppException.NotFound(NoSuchSecret);

            var ids = await _secrets.FindIdsByNameAsync([name], tenantId, cancellationToken);
            if (!ids.TryGetValue(name, out var matches) || matches.Count != 1)
                throw FunctionAppException.NotFound(NoSuchSecret);

            var values = await _secrets.ResolveAsync([matches[0]], tenantId, cancellationToken);
            return values.TryGetValue(matches[0], out var value)
                ? new SecretResponse { Value = value }
                : throw FunctionAppException.NotFound(NoSuchSecret);
        }

        public async Task<WorkflowStartResponse> StartWorkflowAsync(string? sessionToken, string workflowId, WorkflowStartRequest request, CancellationToken cancellationToken = default)
        {
            var tenantId = await AuthenticateAsync(sessionToken, _options.CallsPerMinute, CallsPurpose, cancellationToken);
            if (!IsName(workflowId) || request is null || string.IsNullOrEmpty(request.RequestId) || request.RequestId.Length > 128)
                throw FunctionAppException.BadRequest("workflowId and requestId are required.");
            var executionId = await _parts.Workflows.StartAsync(tenantId, workflowId, request, cancellationToken);
            return new WorkflowStartResponse { ExecutionId = executionId };
        }

        public async Task<string> AuthenticateAsync(string? sessionToken, int perMinute, string purpose, CancellationToken cancellationToken = default)
        {
            var tenantId = await _parts.Sessions.ResolveAsync(sessionToken ?? string.Empty, cancellationToken)
                ?? throw FunctionAppException.Unauthorized();
            if (!_parts.RateLimiter.TryAcquire(purpose + ":" + tenantId, perMinute)) throw FunctionAppException.RateLimited();

            // A tenant switched back to the old path loses its pods' sessions at once.
            var tenant = await _tenants.GetAsync(tenantId, cancellationToken);
            if (tenant?.Runtime != FunctionAppConstants.RuntimePods) throw FunctionAppException.Unauthorized();
            return tenantId;
        }

        private static bool IsName(string? name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            try
            {
                return NamePattern().IsMatch(name);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
