using System.Diagnostics;
using System.Text.Json;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Service;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Scans
{
    /// <summary>
    /// The scan calls of the blocks-functions service (<c>/v1/tenants/{id}/scans/...</c>), 20 s each. Never throws to the
    /// user flow: a service that is down, not configured or does not offer scans yet is <c>unavailable</c>; any other
    /// refusal or an answer that cannot be read is <c>failed</c>.
    /// </summary>
    public interface IFunctionAppScanClient
    {
        Task<CodeScanOutcome> ScanCodeAsync(string tenantId, string? userId, IReadOnlyList<CodeScanFile> files, CancellationToken cancellationToken = default);
        Task<PackageScanAnswer> ScanPackagesAsync(string tenantId, string? userId, IReadOnlyList<PackageRef> packages, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppScanClient"/>
    public sealed class FunctionAppScanClient(IFunctionsServiceClient service, ILogger<FunctionAppScanClient> logger) : IFunctionAppScanClient
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        /// <summary>Not found (no scan API yet), not implemented and unavailable mean "try later", not "broken".</summary>
        private static readonly HashSet<int> UnavailableStatuses = [404, 501, 503];

        public async Task<CodeScanOutcome> ScanCodeAsync(string tenantId, string? userId, IReadOnlyList<CodeScanFile> files, CancellationToken cancellationToken = default)
        {
            var clock = Stopwatch.StartNew();
            var (status, answer) = await CallAsync(tenantId, userId, "code", new { files }, cancellationToken);
            if (answer is null) return new CodeScanOutcome(status, [], clock.ElapsedMilliseconds);
            var body = Read<CodeAnswer>(answer.Value);
            if (body is null) return new CodeScanOutcome(ScanStatus.Failed, [], clock.ElapsedMilliseconds);
            return new CodeScanOutcome(ScanStatus.Done, body.Findings ?? [], body.DurationMs ?? clock.ElapsedMilliseconds);
        }

        public async Task<PackageScanAnswer> ScanPackagesAsync(string tenantId, string? userId, IReadOnlyList<PackageRef> packages, CancellationToken cancellationToken = default)
        {
            var (status, answer) = await CallAsync(tenantId, userId, "packages", new { packages }, cancellationToken);
            if (answer is null) return new PackageScanAnswer(status, []);
            var body = Read<PackagesAnswer>(answer.Value);
            return body is null ? new PackageScanAnswer(ScanStatus.Failed, []) : new PackageScanAnswer(ScanStatus.Done, body.Results ?? []);
        }

        private async Task<(string Status, JsonElement? Answer)> CallAsync(string tenantId, string? userId, string kind, object body, CancellationToken cancellationToken)
        {
            try
            {
                FunctionAppTenantIds.Require(tenantId);
                var path = $"/v1/tenants/{Uri.EscapeDataString(tenantId)}/scans/{kind}";
                var answer = await service.SendAsync(HttpMethod.Post, path, body, userId, ScanLimits.CallTimeout, cancellationToken);
                return answer is { ValueKind: JsonValueKind.Object } ? (ScanStatus.Done, answer) : (ScanStatus.Failed, null);
            }
            catch (FunctionAppException ex)
            {
                logger.LogInformation(ex, "The {Kind} scan was not done: {Status} {Code}", kind, ex.StatusCode, ex.Code);
                return (UnavailableStatuses.Contains(ex.StatusCode) ? ScanStatus.Unavailable : ScanStatus.Failed, null);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogInformation(ex, "The {Kind} scan took too long", kind);
                return (ScanStatus.Unavailable, null);
            }
            catch (JsonException ex)
            {
                logger.LogInformation(ex, "The {Kind} scan answered something that is not JSON", kind);
                return (ScanStatus.Failed, null);
            }
        }

        private static T? Read<T>(JsonElement answer) where T : class
        {
            try
            {
                return answer.Deserialize<T>(Json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private sealed record CodeAnswer(List<CodeScanFinding>? Findings, long? DurationMs);

        private sealed record PackagesAnswer(List<PackageScanResult>? Results);
    }
}
