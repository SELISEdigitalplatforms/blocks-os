using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Scans
{
    /// <summary>Runs one queued code scan: reads the changed <c>.ts</c> files of the commit, asks the service, stores the result.</summary>
    public interface ICodeScanRunner
    {
        Task RunAsync(CodeScanJob job, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ICodeScanRunner"/>
    public sealed class CodeScanRunner(
        IWorkspaceCommitRepository commits,
        IWorkspaceBlobRepository blobs,
        IFunctionAppScanClient client,
        IFunctionAppScanResultRepository results,
        ILogger<CodeScanRunner> logger) : ICodeScanRunner
    {
        public async Task RunAsync(CodeScanJob job, CancellationToken cancellationToken = default)
        {
            CodeScanOutcome outcome;
            try
            {
                outcome = await ScanAsync(job, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Only the type: a message could hold file content.
                logger.LogWarning("Code scan of a commit of tenant {TenantId} failed: {ErrorType}", job.TenantId, ex.GetType().Name); // NOSONAR S6667 — type only
                outcome = new CodeScanOutcome(ScanStatus.Failed, [], 0);
            }
            await results.SaveAsync(new FunctionAppScanResultEntity
            {
                TenantId = job.TenantId,
                CommitId = job.CommitId,
                Status = outcome.Status,
                Findings = [.. outcome.Findings],
                CreatedAt = DateTime.UtcNow,
                DurationMs = outcome.DurationMs,
            }, CancellationToken.None);
        }

        private async Task<CodeScanOutcome> ScanAsync(CodeScanJob job, CancellationToken cancellationToken)
        {
            var commit = await commits.GetAsync(job.TenantId, job.CommitId, cancellationToken);
            if (commit is null) return new CodeScanOutcome(ScanStatus.Failed, [], 0);
            var parent = commit.ParentId is null ? null : await commits.GetAsync(job.TenantId, commit.ParentId, cancellationToken);
            var changed = CodeScanFileSelector.Changed(commit.Files, parent?.Files);
            if (changed.Count == 0) return new CodeScanOutcome(ScanStatus.Done, [], 0);

            var contents = await blobs.GetManyAsync(job.TenantId, changed.Select(f => f.Hash), cancellationToken);
            var files = changed.Where(f => contents.ContainsKey(f.Hash)).Select(f => new CodeScanFile(f.Path, contents[f.Hash])).ToList();
            return await client.ScanCodeAsync(job.TenantId, job.UserId, files, cancellationToken);
        }
    }
}
