using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>
    /// Run list filters. Status ok | error; From/To bound the end time; Before pages backwards (runs older than the last
    /// one shown). Limit 1 to <see cref="FunctionAppRunsService.MaxLimit"/>, default <see cref="FunctionAppRunsService.DefaultLimit"/>.
    /// </summary>
    public sealed record FunctionAppRunsQuery(string? FunctionId = null, string? Status = null, DateTime? From = null, DateTime? To = null, DateTime? Before = null, int? Limit = null);

    /// <summary>
    /// Run history of a tenant's Function App: the <c>FunctionRuns</c> rows of the tenant's function database, read only
    /// through the blocks-functions service run routes. The tenant always comes from the caller's context, never from the request.
    /// </summary>
    public interface IFunctionAppRunsService
    {
        /// <summary>Newest first, without log lines. Answer: <c>{ runs: [...] }</c>.</summary>
        Task<JsonElement?> ListAsync(string tenantId, string? userId, FunctionAppRunsQuery query, CancellationToken cancellationToken = default);

        /// <summary>One run with its late error rows and stored log lines (stored only for failed runs). 404 when unknown or older than 90 days.</summary>
        Task<JsonElement?> GetAsync(string tenantId, string? userId, string requestId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppRunsService"/>
    public sealed partial class FunctionAppRunsService(IFunctionsServiceClient service) : IFunctionAppRunsService
    {
        public const int DefaultLimit = 50;
        public const int MaxLimit = 200;

        [GeneratedRegex("^[\\w.-]{1,128}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex RequestIdPattern();

        public Task<JsonElement?> ListAsync(string tenantId, string? userId, FunctionAppRunsQuery query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (!string.IsNullOrEmpty(query.FunctionId) && !WorkspacePathRules.IsFunctionId(query.FunctionId)) throw FunctionAppException.BadRequest("functionId is not valid.");
            if (query.Status is not (null or "" or "ok" or "error")) throw FunctionAppException.BadRequest("status is ok or error.");
            if (query.From is not null && query.To is not null && query.To <= query.From) throw FunctionAppException.BadRequest("from is before to.");

            var parameters = new List<string> { $"limit={Math.Clamp(query.Limit ?? DefaultLimit, 1, MaxLimit).ToString(CultureInfo.InvariantCulture)}" };
            if (!string.IsNullOrEmpty(query.FunctionId)) parameters.Add($"functionId={Uri.EscapeDataString(query.FunctionId)}");
            if (!string.IsNullOrEmpty(query.Status)) parameters.Add($"status={query.Status}");
            AddTime(parameters, "from", query.From);
            AddTime(parameters, "to", query.To);
            AddTime(parameters, "before", query.Before);
            return service.SendAsync(HttpMethod.Get, $"{RunsPath(tenantId)}?{string.Join('&', parameters)}", null, userId, cancellationToken);
        }

        public Task<JsonElement?> GetAsync(string tenantId, string? userId, string requestId, CancellationToken cancellationToken = default)
        {
            if (!IsRequestId(requestId)) throw FunctionAppException.BadRequest("requestId is not valid.");
            return service.SendAsync(HttpMethod.Get, $"{RunsPath(tenantId)}/{Uri.EscapeDataString(requestId)}", null, userId, cancellationToken);
        }

        private static string RunsPath(string tenantId)
            => string.IsNullOrEmpty(tenantId)
                ? throw FunctionAppException.BadRequest("The tenant is not known.")
                : $"/v1/tenants/{Uri.EscapeDataString(tenantId)}/runs";

        private static void AddTime(List<string> parameters, string name, DateTime? value)
        {
            if (value is { } time) parameters.Add($"{name}={Uri.EscapeDataString(time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))}");
        }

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
