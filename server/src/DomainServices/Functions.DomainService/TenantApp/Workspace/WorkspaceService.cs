namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// Editing the tenant workspace: each user has a working copy on top of a commit. Every change names the
    /// working copy version it was made on; a stale version answers 409 (another tab or request saved first).
    /// </summary>
    public interface IWorkspaceService
    {
        Task<WorkingCopyView> GetWorkingCopyAsync(string tenantId, string userId, CancellationToken cancellationToken = default);

        /// <summary>A file of the working copy, or of <paramref name="commitId"/> when given.</summary>
        Task<WorkspaceFileContent> GetFileAsync(string tenantId, string userId, string path, string? commitId, CancellationToken cancellationToken = default);

        Task<WorkspaceSaveResult> SaveFileAsync(string tenantId, string userId, string path, string content, long expectedVersion, CancellationToken cancellationToken = default);
        Task<long> DeleteFileAsync(string tenantId, string userId, string path, long expectedVersion, CancellationToken cancellationToken = default);

        /// <summary>Drops every uncommitted change.</summary>
        Task DiscardAsync(string tenantId, string userId, CancellationToken cancellationToken = default);

        /// <summary>Working copy against its base (no commits given), or <paramref name="fromCommitId"/> against <paramref name="toCommitId"/>.</summary>
        Task<IReadOnlyList<WorkspaceDiffEntry>> DiffAsync(string tenantId, string userId, string? fromCommitId, string? toCommitId, CancellationToken cancellationToken = default);

        /// <summary>Puts a commit's files (or one file) into the working copy; commit to make it the head.</summary>
        Task<long> RestoreAsync(string tenantId, string userId, string commitId, string? path, long expectedVersion, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IWorkspaceService"/>
    public sealed class WorkspaceService : IWorkspaceService
    {
        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly IWorkingCopyRepository _copies;
        private readonly IWorkspaceFileChecker _checker;

        public WorkspaceService(IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies, IWorkspaceFileChecker checker)
        {
            _blobs = blobs;
            _commits = commits;
            _copies = copies;
            _checker = checker;
        }

        public async Task<WorkingCopyView> GetWorkingCopyAsync(string tenantId, string userId, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            var head = await _commits.GetHeadAsync(tenantId, cancellationToken);
            var copy = await LoadOrStartAsync(tenantId, userId, head, cancellationToken);
            var baseFiles = await FilesOfAsync(tenantId, copy.BaseCommitId, cancellationToken);
            var files = WorkspaceSnapshots.Compare(baseFiles, copy.Files)
                .Select(c => new WorkspaceFileView(c.Path, c.New?.Hash ?? c.Old!.Hash, c.New?.Size ?? 0, c.Status))
                .ToList();
            return new WorkingCopyView(copy.BaseCommitId, head?.CommitId, copy.Version, copy.BaseCommitId != head?.CommitId, files, copy.Conflicts);
        }

        public async Task<WorkspaceFileContent> GetFileAsync(string tenantId, string userId, string path, string? commitId, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            WorkspacePathRules.Require(path);
            IReadOnlyList<WorkspaceFileRef> files = string.IsNullOrEmpty(commitId)
                ? (await LoadOrStartAsync(tenantId, userId, await _commits.GetHeadAsync(tenantId, cancellationToken), cancellationToken)).Files
                : await FilesOfAsync(tenantId, commitId, cancellationToken, required: true);
            var file = files.FirstOrDefault(f => f.Path == path) ?? throw FunctionAppException.NotFound("No such file.");
            var contents = await _blobs.GetManyAsync(tenantId, [file.Hash], cancellationToken);
            return new WorkspaceFileContent(path, file.Hash, contents.GetValueOrDefault(file.Hash) ?? throw FunctionAppException.Unavailable("The file content is missing."));
        }

        public async Task<WorkspaceSaveResult> SaveFileAsync(string tenantId, string userId, string path, string content, long expectedVersion, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            WorkspacePathRules.Require(path);
            content ??= string.Empty;
            var size = WorkspacePathRules.SizeOf(content);
            if (size > WorkspacePathRules.MaxFileBytes) throw new FunctionAppException(413, FunctionAppCodes.TooLarge, "A file is at most 512 KiB.");
            var settingsProblem = WorkspaceSettings.Problem(path, content);
            if (settingsProblem is not null) throw FunctionAppException.BadRequest(settingsProblem);

            var copy = await LoadForChangeAsync(tenantId, userId, expectedVersion, cancellationToken);
            var hash = await _blobs.PutAsync(tenantId, content, cancellationToken);
            copy.Files.RemoveAll(f => f.Path == path);
            copy.Files.Add(new WorkspaceFileRef { Path = path, Hash = hash, Size = size });
            WorkspacePathRules.RequireSnapshot(copy.Files);
            if (!ThreeWayMerge.HasMarkers(content)) copy.Conflicts.Remove(path);
            await SaveAsync(copy, expectedVersion, cancellationToken);
            var findings = WorkspacePathRules.IsSource(path) ? await _checker.CheckAsync(tenantId, path, content, cancellationToken) : [];
            return new WorkspaceSaveResult(copy.Version, hash, findings);
        }

        public async Task<long> DeleteFileAsync(string tenantId, string userId, string path, long expectedVersion, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            WorkspacePathRules.Require(path);
            var copy = await LoadForChangeAsync(tenantId, userId, expectedVersion, cancellationToken);
            if (copy.Files.RemoveAll(f => f.Path == path) == 0) throw FunctionAppException.NotFound("No such file.");
            copy.Conflicts.Remove(path);
            await SaveAsync(copy, expectedVersion, cancellationToken);
            return copy.Version;
        }

        public Task DiscardAsync(string tenantId, string userId, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            return _copies.DeleteAsync(tenantId, userId, cancellationToken);
        }

        public async Task<IReadOnlyList<WorkspaceDiffEntry>> DiffAsync(string tenantId, string userId, string? fromCommitId, string? toCommitId, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            IReadOnlyList<WorkspaceFileRef> from, to;
            if (string.IsNullOrEmpty(fromCommitId) && string.IsNullOrEmpty(toCommitId))
            {
                var copy = await LoadOrStartAsync(tenantId, userId, await _commits.GetHeadAsync(tenantId, cancellationToken), cancellationToken);
                from = await FilesOfAsync(tenantId, copy.BaseCommitId, cancellationToken);
                to = copy.Files;
            }
            else
            {
                from = await FilesOfAsync(tenantId, fromCommitId, cancellationToken, required: !string.IsNullOrEmpty(fromCommitId));
                to = await FilesOfAsync(tenantId, toCommitId, cancellationToken, required: true);
            }

            var changes = WorkspaceSnapshots.Compare(from, to).Where(c => c.Status != WorkspaceFileStatus.Unchanged).ToList();
            var contents = await _blobs.GetManyAsync(tenantId, changes.SelectMany(c => new[] { c.Old?.Hash, c.New?.Hash }).Where(h => h is not null).Select(h => h!), cancellationToken);
            return [.. changes.Select(c => new WorkspaceDiffEntry(c.Path, c.Status,
                c.Old is null ? null : contents.GetValueOrDefault(c.Old.Hash),
                c.New is null ? null : contents.GetValueOrDefault(c.New.Hash)))];
        }

        public async Task<long> RestoreAsync(string tenantId, string userId, string commitId, string? path, long expectedVersion, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            var source = await FilesOfAsync(tenantId, commitId, cancellationToken, required: true);
            var copy = await LoadForChangeAsync(tenantId, userId, expectedVersion, cancellationToken);
            if (string.IsNullOrEmpty(path))
            {
                copy.Files = [.. source.Select(WorkspaceSnapshots.Copy)];
                copy.Conflicts.Clear();
            }
            else
            {
                WorkspacePathRules.Require(path);
                copy.Files.RemoveAll(f => f.Path == path);
                var file = source.FirstOrDefault(f => f.Path == path);
                if (file is not null) copy.Files.Add(WorkspaceSnapshots.Copy(file));
                copy.Conflicts.Remove(path);
            }
            await SaveAsync(copy, expectedVersion, cancellationToken);
            return copy.Version;
        }

        private async Task<WorkingCopyEntity> LoadForChangeAsync(string tenantId, string userId, long expectedVersion, CancellationToken cancellationToken)
        {
            var copy = await LoadOrStartAsync(tenantId, userId, await _commits.GetHeadAsync(tenantId, cancellationToken), cancellationToken);
            if (copy.Version != expectedVersion) throw StaleVersion();
            return copy;
        }

        private async Task SaveAsync(WorkingCopyEntity copy, long expectedVersion, CancellationToken cancellationToken)
        {
            if (!await _copies.SaveAsync(copy, expectedVersion, cancellationToken)) throw StaleVersion();
        }

        /// <summary>The stored working copy, or a new one (version 0, not stored yet) on the head.</summary>
        private async Task<WorkingCopyEntity> LoadOrStartAsync(string tenantId, string userId, WorkspaceHeadEntity? head, CancellationToken cancellationToken)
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

        private async Task<List<WorkspaceFileRef>> DefaultFilesAsync(string tenantId, CancellationToken cancellationToken)
        {
            var files = new List<WorkspaceFileRef>();
            foreach (var (path, content) in WorkspaceDefaults.Files)
            {
                files.Add(new WorkspaceFileRef { Path = path, Hash = await _blobs.PutAsync(tenantId, content, cancellationToken), Size = WorkspacePathRules.SizeOf(content) });
            }
            return files;
        }

        private async Task<IReadOnlyList<WorkspaceFileRef>> FilesOfAsync(string tenantId, string? commitId, CancellationToken cancellationToken, bool required = false)
        {
            if (string.IsNullOrEmpty(commitId))
            {
                return required ? throw FunctionAppException.BadRequest("A commit id is required.") : [];
            }
            var commit = await _commits.GetAsync(tenantId, commitId, cancellationToken);
            return commit?.Files ?? throw FunctionAppException.NotFound("No such commit.");
        }

        private static FunctionAppException StaleVersion()
            => FunctionAppException.Conflict("The working copy changed since you loaded it; reload and apply your change again.");

        internal static void RequireUser(string? userId)
        {
            if (string.IsNullOrEmpty(userId)) throw FunctionAppException.Unauthorized();
        }
    }
}
