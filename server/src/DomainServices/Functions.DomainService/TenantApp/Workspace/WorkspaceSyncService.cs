namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>Bringing the head into a working copy without committing, and the three sides of a conflict.</summary>
    public interface IWorkspaceSyncService
    {
        /// <summary>Merges the head into the working copy (same merge as a commit); conflicts stay in the copy with markers.</summary>
        Task<WorkspaceUpdateResult> UpdateAsync(string tenantId, string userId, long expectedVersion, CancellationToken cancellationToken = default);

        /// <summary>Base, theirs, yours and the current file of a conflicting path; 404 when the path is no conflict.</summary>
        Task<WorkspaceConflictView> GetConflictAsync(string tenantId, string userId, string path, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IWorkspaceSyncService"/>
    public sealed class WorkspaceSyncService : IWorkspaceSyncService
    {
        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly WorkspaceDrafts _drafts;
        private readonly WorkspaceMergeSteps _merge;

        public WorkspaceSyncService(IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies)
        {
            _blobs = blobs;
            _commits = commits;
            _drafts = new WorkspaceDrafts(blobs, commits, copies);
            _merge = new WorkspaceMergeSteps(blobs, _drafts);
        }

        public async Task<WorkspaceUpdateResult> UpdateAsync(string tenantId, string userId, long expectedVersion, CancellationToken cancellationToken = default)
        {
            WorkspaceService.RequireUser(userId);
            var head = await _drafts.HeadAsync(tenantId, cancellationToken);
            var copy = await _drafts.LoadOrStartAsync(tenantId, userId, head, cancellationToken);
            if (copy.Version != expectedVersion) throw WorkspaceDrafts.StaleVersion();
            if (copy.BaseCommitId == head?.CommitId) return new WorkspaceUpdateResult(copy.Version, copy.Conflicts);

            // Merging over open markers would nest them; the user resolves the last merge first.
            await _merge.RequireResolvedAsync(tenantId, copy, cancellationToken);
            var outcome = await _merge.MergeAsync(tenantId, copy.BaseCommitId, head?.CommitId, copy.Files, cancellationToken);
            WorkspaceMergeSteps.Apply(copy, head?.CommitId, outcome);
            WorkspacePathRules.RequireSnapshot(copy.Files);
            await _drafts.SaveAsync(copy, expectedVersion, cancellationToken);
            return new WorkspaceUpdateResult(copy.Version, copy.Conflicts);
        }

        public async Task<WorkspaceConflictView> GetConflictAsync(string tenantId, string userId, string path, CancellationToken cancellationToken = default)
        {
            WorkspaceService.RequireUser(userId);
            WorkspacePathRules.RequireExisting(path);
            var copy = await _drafts.LoadAsync(tenantId, userId, cancellationToken);
            var side = copy.ConflictSides.FirstOrDefault(s => s.Path == path) ?? throw FunctionAppException.NotFound("This file has no conflict.");
            var merged = copy.Files.FirstOrDefault(f => f.Path == path)?.Hash;
            var hashes = new[] { side.BaseHash, side.TheirsHash, side.YoursHash, merged }.Where(h => h is not null).Select(h => h!);
            var contents = await _blobs.GetManyAsync(tenantId, hashes, cancellationToken);
            string? Text(string? hash) => hash is null ? null : contents.GetValueOrDefault(hash);
            return new WorkspaceConflictView(path, copy.ConflictBaseCommitId, copy.BaseCommitId,
                Text(side.BaseHash), Text(side.TheirsHash), Text(side.YoursHash), Text(merged));
        }
    }
}
