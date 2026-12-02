namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>A merge result plus the three sides of each conflicting path.</summary>
    internal sealed record WorkspaceMergeOutcome(WorkspaceMergeResult Result, IReadOnlyList<WorkspaceConflictSide> Sides);

    /// <summary>
    /// Merging the head into a working copy, shared by the commit (head moved) and "update from head": 3-way merge
    /// against the copy's base, then the copy takes the result, its conflicts and their sides.
    /// </summary>
    internal sealed class WorkspaceMergeSteps
    {
        private readonly IWorkspaceBlobRepository _blobs;
        private readonly WorkspaceDrafts _drafts;

        public WorkspaceMergeSteps(IWorkspaceBlobRepository blobs, WorkspaceDrafts drafts)
        {
            _blobs = blobs;
            _drafts = drafts;
        }

        public async Task<WorkspaceMergeOutcome> MergeAsync(string tenantId, string? baseId, string? headId, IReadOnlyList<WorkspaceFileRef> yours, CancellationToken cancellationToken)
        {
            var baseFiles = await _drafts.FilesOfAsync(tenantId, baseId, cancellationToken);
            var theirs = await _drafts.FilesOfAsync(tenantId, headId, cancellationToken);
            var result = await WorkspaceMerger.MergeAsync(baseFiles, theirs, yours,
                hashes => _blobs.GetManyAsync(tenantId, hashes, cancellationToken),
                content => _blobs.PutAsync(tenantId, content, cancellationToken));
            var (b, t, y) = (WorkspaceSnapshots.ByPath(baseFiles), WorkspaceSnapshots.ByPath(theirs), WorkspaceSnapshots.ByPath(yours));
            var sides = result.Conflicts.Select(path => new WorkspaceConflictSide
            {
                Path = path,
                BaseHash = b.GetValueOrDefault(path)?.Hash,
                TheirsHash = t.GetValueOrDefault(path)?.Hash,
                YoursHash = y.GetValueOrDefault(path)?.Hash,
            }).ToList();
            return new WorkspaceMergeOutcome(result, sides);
        }

        /// <summary>The copy now sits on <paramref name="headId"/> with the merged files; the old base is the conflicts' base side.</summary>
        public static void Apply(WorkingCopyEntity copy, string? headId, WorkspaceMergeOutcome outcome)
        {
            var oldBase = copy.BaseCommitId;
            copy.BaseCommitId = headId;
            copy.Files = [.. outcome.Result.Files];
            copy.Conflicts = [.. outcome.Result.Conflicts];
            copy.ConflictSides = [.. outcome.Sides];
            copy.ConflictBaseCommitId = copy.Conflicts.Count > 0 ? oldBase : null;
        }

        /// <summary>409 while a conflicting file still holds conflict markers.</summary>
        public async Task RequireResolvedAsync(string tenantId, WorkingCopyEntity copy, CancellationToken cancellationToken)
        {
            if (copy.Conflicts.Count == 0) return;
            var files = copy.Files.Where(f => copy.Conflicts.Contains(f.Path)).ToList();
            var contents = await _blobs.GetManyAsync(tenantId, files.Select(f => f.Hash), cancellationToken);
            var open = files.Where(f => contents.TryGetValue(f.Hash, out var text) && ThreeWayMerge.HasMarkers(text)).Select(f => f.Path).ToList();
            if (open.Count > 0) throw new FunctionAppException(409, FunctionAppCodes.MergeConflict, "Resolve the conflict markers first: " + string.Join(", ", open));
        }
    }
}
