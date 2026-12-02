using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Scans
{
    /// <summary>The code scan of saved versions (warn only): asked after each new commit, read by the editor.</summary>
    public interface IFunctionAppCodeScanService
    {
        /// <summary>
        /// Marks the commit <c>pending</c> and queues its scan. Never throws: the commit stands whatever happens here.
        /// Answers the status to show (<c>pending</c>, or null when the scan could not be asked).
        /// </summary>
        Task<string?> RequestAsync(string tenantId, string? userId, string commitId, CancellationToken cancellationToken = default);

        /// <summary>The result of one commit; <c>none</c> when no scan was asked for it (or it expired).</summary>
        Task<CodeScanView> GetAsync(string tenantId, string commitId, CancellationToken cancellationToken = default);

        /// <summary>Commit id → scan status for the commits that have one (empty when the store cannot be read).</summary>
        Task<IReadOnlyDictionary<string, string>> GetStatusesAsync(string tenantId, IReadOnlyCollection<string> commitIds, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppCodeScanService"/>
    public sealed class FunctionAppCodeScanService(
        IFunctionAppScanResultRepository results, ICodeScanQueue queue, ILogger<FunctionAppCodeScanService> logger) : IFunctionAppCodeScanService
    {
        public async Task<string?> RequestAsync(string tenantId, string? userId, string commitId, CancellationToken cancellationToken = default)
        {
            try
            {
                await results.SaveAsync(new FunctionAppScanResultEntity
                {
                    TenantId = tenantId,
                    CommitId = commitId,
                    Status = ScanStatus.Pending,
                    CreatedAt = DateTime.UtcNow,
                }, cancellationToken);
                return queue.Enqueue(new CodeScanJob(tenantId, commitId, userId)) ? ScanStatus.Pending : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Could not ask the code scan of a commit of tenant {TenantId}: {ErrorType}", tenantId, ex.GetType().Name); // NOSONAR S6667 — type only
                return null;
            }
        }

        public Task<CodeScanView> GetAsync(string tenantId, string commitId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(commitId) || commitId.Length > 64) throw FunctionAppException.BadRequest("A commit id is required.");
            return GetCoreAsync(tenantId, commitId, cancellationToken);
        }

        private async Task<CodeScanView> GetCoreAsync(string tenantId, string commitId, CancellationToken cancellationToken)
        {
            var result = await results.GetAsync(tenantId, commitId, cancellationToken);
            return result is null
                ? new CodeScanView(commitId, ScanStatus.None, [], 0)
                : new CodeScanView(commitId, result.Status, result.Findings, result.DurationMs);
        }

        public async Task<IReadOnlyDictionary<string, string>> GetStatusesAsync(string tenantId, IReadOnlyCollection<string> commitIds, CancellationToken cancellationToken = default)
        {
            try
            {
                return await results.GetStatusesAsync(tenantId, commitIds, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The history must load even when the scan store cannot be read.
                logger.LogWarning("Could not read code scan statuses of tenant {TenantId}: {ErrorType}", tenantId, ex.GetType().Name); // NOSONAR S6667 — type only
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }
    }
}
