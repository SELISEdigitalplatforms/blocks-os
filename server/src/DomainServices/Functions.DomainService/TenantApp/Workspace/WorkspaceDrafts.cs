namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// Loading and saving a user's working copy (the draft), shared by the workspace services: start on the head (or
    /// the default files), check the expected version, save with compare-and-swap, read a commit's files.
    /// </summary>
    internal sealed class WorkspaceDrafts
    {
        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly IWorkingCopyRepository _copies;

        public WorkspaceDrafts(IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies)
        {
            _blobs = blobs;
            _commits = commits;
            _copies = copies;
        }

        /// <summary>The stored working copy, or a new one (version 0, not stored yet) on the head.</summary>
        public async Task<WorkingCopyEntity> LoadAsync(string tenantId, string userId, CancellationToken cancellationToken)
            => await LoadOrStartAsync(tenantId, userId, await _commits.GetHeadAsync(tenantId, cancellationToken), cancellationToken);

        /// <summary>The working copy when it is still at <paramref name="expectedVersion"/>; 409 otherwise.</summary>
        public async Task<WorkingCopyEntity> LoadForChangeAsync(string tenantId, string userId, long expectedVersion, CancellationToken cancellationToken)
        {
            var copy = await LoadAsync(tenantId, userId, cancellationToken);
            if (copy.Version != expectedVersion) throw StaleVersion();
            return copy;
        }

        /// <inheritdoc cref="LoadAsync"/>
        public async Task<WorkingCopyEntity> LoadOrStartAsync(string tenantId, string userId, WorkspaceHeadEntity? head, CancellationToken cancellationToken)
        {
            var copy = await _copies.GetAsync(tenantId, userId, cancellationToken);
            if (copy is not null) return copy;
            if (head?.CommitId is null)
            {
                // A workspace nobody committed to yet starts with the default files (uncommitted, marked added).
                return new WorkingCopyEntity { TenantId = tenantId, UserId = userId, BaseCommitId = null, Files = await DefaultFilesAsync(tenantId, cancellationToken) };
            }
            var files = await FilesOfAsync(tenantId, head.CommitId, cancellationToken);
            return new WorkingCopyEntity { TenantId = tenantId, UserId = userId, BaseCommitId = head.CommitId, Files = [.. files.Select(WorkspaceSnapshots.Copy)] };
        }

        /// <summary>Saves with one version bump; 409 when another save won.</summary>
        public async Task SaveAsync(WorkingCopyEntity copy, long expectedVersion, CancellationToken cancellationToken)
        {
            if (!await _copies.SaveAsync(copy, expectedVersion, cancellationToken)) throw StaleVersion();
        }

        /// <summary>The files of a commit; an empty id is no files (or 400 when <paramref name="required"/>), an unknown one 404.</summary>
        public async Task<IReadOnlyList<WorkspaceFileRef>> FilesOfAsync(string tenantId, string? commitId, CancellationToken cancellationToken, bool required = false)
        {
            if (string.IsNullOrEmpty(commitId))
            {
                return required ? throw FunctionAppException.BadRequest("A commit id is required.") : [];
            }
            var commit = await _commits.GetAsync(tenantId, commitId, cancellationToken);
            return commit?.Files ?? throw FunctionAppException.NotFound("No such commit.");
        }

        /// <summary>The default file at <paramref name="path"/> (stored as a blob), or null when the path is not a default file.</summary>
        public async Task<WorkspaceFileRef?> DefaultFileAsync(string tenantId, string path, CancellationToken cancellationToken)
        {
            if (!WorkspaceDefaults.Files.TryGetValue(path, out var content)) return null;
            return new WorkspaceFileRef { Path = path, Hash = await _blobs.PutAsync(tenantId, content, cancellationToken), Size = WorkspacePathRules.SizeOf(content) };
        }

        private async Task<List<WorkspaceFileRef>> DefaultFilesAsync(string tenantId, CancellationToken cancellationToken)
        {
            var files = new List<WorkspaceFileRef>();
            foreach (var path in WorkspaceDefaults.Files.Keys)
            {
                files.Add((await DefaultFileAsync(tenantId, path, cancellationToken))!);
            }
            return files;
        }

        public static FunctionAppException StaleVersion()
            => FunctionAppException.Conflict("The working copy changed since you loaded it; reload and apply your change again.");
    }

    /// <summary>Keeps the conflict list and the conflict sides of a working copy in step.</summary>
    internal static class WorkspaceConflictState
    {
        /// <summary>The path is no longer a conflict (resolved, deleted, discarded or restored).</summary>
        public static void Drop(WorkingCopyEntity copy, string path)
        {
            copy.Conflicts.Remove(path);
            copy.ConflictSides.RemoveAll(s => s.Path == path);
            if (copy.Conflicts.Count == 0) Clear(copy);
        }

        public static void Clear(WorkingCopyEntity copy)
        {
            copy.Conflicts.Clear();
            copy.ConflictSides.Clear();
            copy.ConflictBaseCommitId = null;
        }
    }
}
