using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// Loading and saving a user's working copy (the draft), shared by the workspace services: start on the head (or
    /// the default files), check the expected version, save with compare-and-swap, read a commit's files.
    /// A head or draft that names a commit no longer stored is not an error: the editor starts from what exists.
    /// </summary>
    internal sealed class WorkspaceDrafts
    {
        /// <summary><see cref="WorkingCopyEntity.Notice"/>: the head named a missing commit; the draft starts as if nothing was committed.</summary>
        public const string HeadCommitMissing = "HEAD_COMMIT_MISSING";
        /// <summary><see cref="WorkingCopyEntity.Notice"/>: the draft's base commit was missing; its files now sit on the head.</summary>
        public const string BaseCommitMissing = "BASE_COMMIT_MISSING";

        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly IWorkingCopyRepository _copies;
        private readonly ILogger? _logger;

        public WorkspaceDrafts(IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies, ILogger? logger = null)
        {
            _blobs = blobs;
            _commits = commits;
            _copies = copies;
            _logger = logger;
        }

        /// <summary>The stored working copy, or a new one (version 0, not stored yet) on the head.</summary>
        public async Task<WorkingCopyEntity> LoadAsync(string tenantId, string userId, CancellationToken cancellationToken)
            => await LoadOrStartAsync(tenantId, userId, await HeadAsync(tenantId, cancellationToken), cancellationToken);

        /// <summary>
        /// The head. One whose commit is no longer stored counts as "nothing committed yet": its version is kept, so the
        /// next commit still moves the head with compare-and-swap.
        /// </summary>
        public async Task<WorkspaceHeadEntity?> HeadAsync(string tenantId, CancellationToken cancellationToken)
        {
            var head = await _commits.GetHeadAsync(tenantId, cancellationToken);
            if (head?.CommitId is null || await _commits.GetAsync(tenantId, head.CommitId, cancellationToken) is not null) return head;

            _logger?.LogWarning("Workspace head of tenant {TenantId} names missing commit {CommitId}; treated as no commit yet", tenantId, head.CommitId);
            return new WorkspaceHeadEntity { Id = head.Id, TenantId = head.TenantId, CommitId = null, Version = head.Version, UpdatedAt = head.UpdatedAt, MissingCommitId = head.CommitId };
        }

        /// <summary>
        /// A draft whose base commit is no longer stored is moved onto <paramref name="head"/> (from <see cref="HeadAsync"/>);
        /// its files, the user's edits, stay. Changed in memory only: the next save stores the new base.
        /// </summary>
        public async Task<WorkingCopyEntity> KeepOnExistingBaseAsync(WorkingCopyEntity copy, WorkspaceHeadEntity? head, CancellationToken cancellationToken)
        {
            if (copy.BaseCommitId is null || await _commits.GetAsync(copy.TenantId, copy.BaseCommitId, cancellationToken) is not null) return copy;

            _logger?.LogWarning("Working copy of tenant {TenantId} is based on missing commit {CommitId}; moved onto the head", copy.TenantId, copy.BaseCommitId);
            copy.BaseCommitId = head?.CommitId;
            copy.Notice = BaseCommitMissing;
            return copy;
        }

        /// <summary>The working copy when it is still at <paramref name="expectedVersion"/>; 409 otherwise.</summary>
        public async Task<WorkingCopyEntity> LoadForChangeAsync(string tenantId, string userId, long expectedVersion, CancellationToken cancellationToken)
        {
            var copy = await LoadAsync(tenantId, userId, cancellationToken);
            if (copy.Version != expectedVersion) throw StaleVersion();
            return copy;
        }

        /// <inheritdoc cref="LoadAsync"/>
        /// <param name="head">From <see cref="HeadAsync"/>, so it never names a missing commit.</param>
        public async Task<WorkingCopyEntity> LoadOrStartAsync(string tenantId, string userId, WorkspaceHeadEntity? head, CancellationToken cancellationToken)
        {
            var copy = await _copies.GetAsync(tenantId, userId, cancellationToken);
            if (copy is not null) return await KeepOnExistingBaseAsync(copy, head, cancellationToken);
            if (head?.CommitId is null)
            {
                // A workspace nobody committed to yet starts with the default files (uncommitted, marked added).
                var notice = head?.MissingCommitId is null ? null : HeadCommitMissing;
                return new WorkingCopyEntity { TenantId = tenantId, UserId = userId, BaseCommitId = null, Files = await DefaultFilesAsync(tenantId, cancellationToken), Notice = notice };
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
