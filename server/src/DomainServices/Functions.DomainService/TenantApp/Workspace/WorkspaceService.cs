using Functions.DomainService.TenantApp.Access;
using Microsoft.Extensions.Logging;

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

        /// <summary>
        /// With <paramref name="path"/>: that file goes back to the base version (no base: an added file is removed, a
        /// default file gets its default content). Without: every uncommitted change is dropped. A given
        /// <paramref name="expectedVersion"/> must match (409 otherwise). Returns the working copy version.
        /// </summary>
        Task<long> DiscardAsync(string tenantId, string userId, string? path, long? expectedVersion, CancellationToken cancellationToken = default);

        /// <summary>
        /// Working copy against its base (no ids given), or <paramref name="fromId"/> against <paramref name="toId"/>;
        /// each id is a commit id or <c>draft</c> (the working copy). Only <paramref name="path"/> when given.
        /// </summary>
        Task<IReadOnlyList<WorkspaceDiffEntry>> DiffAsync(string tenantId, string userId, WorkspaceDiffQuery query, CancellationToken cancellationToken = default);

        /// <summary>Same as <see cref="DiffAsync"/> with paths and status only (no contents).</summary>
        Task<IReadOnlyList<WorkspaceDiffSummaryEntry>> DiffSummaryAsync(string tenantId, string userId, WorkspaceDiffQuery query, CancellationToken cancellationToken = default);

        /// <summary>Puts a commit's files (or one file) into the working copy; commit to make it the head.</summary>
        Task<long> RestoreAsync(string tenantId, string userId, string commitId, string? path, long expectedVersion, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IWorkspaceService"/>
    public sealed class WorkspaceService : IWorkspaceService
    {
        /// <summary>The diff id of the working copy.</summary>
        public const string DraftId = "draft";

        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly IWorkingCopyRepository _copies;
        private readonly IWorkspaceFileChecker _checker;
        private readonly WorkspaceDrafts _drafts;
        private readonly IFunctionPermissionService? _permissions;

        /// <param name="permissions">Registers the IAM permission of a function's <c>access.resource</c> on save; null = none (tests).</param>
        /// <param name="logger">Warns when a head or draft names a missing commit; null = none (tests).</param>
        public WorkspaceService(IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies, IWorkspaceFileChecker checker, IFunctionPermissionService? permissions = null, ILogger<WorkspaceService>? logger = null)
        {
            _blobs = blobs;
            _commits = commits;
            _copies = copies;
            _checker = checker;
            _permissions = permissions;
            _drafts = new WorkspaceDrafts(blobs, commits, copies, logger);
        }

        public async Task<WorkingCopyView> GetWorkingCopyAsync(string tenantId, string userId, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            var head = await _drafts.HeadAsync(tenantId, cancellationToken);
            var copy = await _drafts.LoadOrStartAsync(tenantId, userId, head, cancellationToken);
            var baseFiles = await _drafts.FilesOfAsync(tenantId, copy.BaseCommitId, cancellationToken);
            var files = WorkspaceSnapshots.Compare(baseFiles, copy.Files)
                .Select(c => new WorkspaceFileView(c.Path, c.New?.Hash ?? c.Old!.Hash, c.New?.Size ?? 0, c.Status))
                .ToList();
            return new WorkingCopyView(copy.BaseCommitId, head?.CommitId, copy.Version, copy.BaseCommitId != head?.CommitId, files, copy.Conflicts, copy.Notice);
        }

        public async Task<WorkspaceFileContent> GetFileAsync(string tenantId, string userId, string path, string? commitId, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            WorkspacePathRules.Require(path);
            IReadOnlyList<WorkspaceFileRef> files = string.IsNullOrEmpty(commitId)
                ? (await _drafts.LoadAsync(tenantId, userId, cancellationToken)).Files
                : await _drafts.FilesOfAsync(tenantId, commitId, cancellationToken, required: true);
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

            var copy = await _drafts.LoadForChangeAsync(tenantId, userId, expectedVersion, cancellationToken);
            await RegisterPermissionAsync(tenantId, userId, path, content, copy, cancellationToken);
            var hash = await _blobs.PutAsync(tenantId, content, cancellationToken);
            copy.Files.RemoveAll(f => f.Path == path);
            copy.Files.Add(new WorkspaceFileRef { Path = path, Hash = hash, Size = size });
            WorkspacePathRules.RequireSnapshot(copy.Files);
            if (!ThreeWayMerge.HasMarkers(content)) WorkspaceConflictState.Drop(copy, path);
            await _drafts.SaveAsync(copy, expectedVersion, cancellationToken);
            var findings = WorkspacePathRules.IsSource(path) ? await _checker.CheckAsync(tenantId, path, content, cancellationToken) : [];
            return new WorkspaceSaveResult(copy.Version, hash, findings);
        }

        /// <summary>
        /// Before a function settings file with <c>access.resource</c> is stored: its IAM permission exists (a failure
        /// refuses the save, so a retry does both). A save that then loses to a newer version leaves an unused permission
        /// with no roles, which the next deploy archives.
        /// </summary>
        private async Task RegisterPermissionAsync(string tenantId, string userId, string path, string content, WorkingCopyEntity copy, CancellationToken cancellationToken)
        {
            if (_permissions is null || WorkspaceAccessRules.ResourceOf(content) is null) return;
            var functionId = FunctionResourceUsage.FunctionIdOfSettings(path);
            if (functionId is null) return;
            var old = copy.Files.FirstOrDefault(f => f.Path == path);
            var oldContent = old is null ? null : (await _blobs.GetManyAsync(tenantId, [old.Hash], cancellationToken)).GetValueOrDefault(old.Hash);
            await _permissions.RegisterAsync(new FunctionSettingsSave(tenantId, userId, functionId, oldContent, content), cancellationToken);
        }

        public async Task<long> DeleteFileAsync(string tenantId, string userId, string path, long expectedVersion, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            WorkspacePathRules.Require(path);
            var copy = await _drafts.LoadForChangeAsync(tenantId, userId, expectedVersion, cancellationToken);
            if (copy.Files.RemoveAll(f => f.Path == path) == 0) throw FunctionAppException.NotFound("No such file.");
            WorkspaceConflictState.Drop(copy, path);
            await _drafts.SaveAsync(copy, expectedVersion, cancellationToken);
            return copy.Version;
        }

        public async Task<long> DiscardAsync(string tenantId, string userId, string? path, long? expectedVersion, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            if (!string.IsNullOrEmpty(path)) return await DiscardFileAsync(tenantId, userId, path, expectedVersion, cancellationToken);
            if (expectedVersion is null)
            {
                await _copies.DeleteAsync(tenantId, userId, cancellationToken);
                return 0;
            }

            var stored = await _copies.GetAsync(tenantId, userId, cancellationToken);
            var gone = stored is null ? expectedVersion == 0 : await _copies.DeleteIfVersionAsync(tenantId, userId, expectedVersion.Value, cancellationToken);
            return gone ? 0 : throw WorkspaceDrafts.StaleVersion();
        }

        private async Task<long> DiscardFileAsync(string tenantId, string userId, string path, long? expectedVersion, CancellationToken cancellationToken)
        {
            WorkspacePathRules.Require(path);
            var copy = expectedVersion is { } version
                ? await _drafts.LoadForChangeAsync(tenantId, userId, version, cancellationToken)
                : await _drafts.LoadAsync(tenantId, userId, cancellationToken);
            var loaded = copy.Version;
            var original = copy.BaseCommitId is null
                ? await _drafts.DefaultFileAsync(tenantId, path, cancellationToken)
                : (await _drafts.FilesOfAsync(tenantId, copy.BaseCommitId, cancellationToken)).FirstOrDefault(f => f.Path == path);
            var current = copy.Files.FirstOrDefault(f => f.Path == path);
            if (current?.Hash == original?.Hash && !copy.Conflicts.Contains(path)) return loaded;

            copy.Files.RemoveAll(f => f.Path == path);
            if (original is not null) copy.Files.Add(WorkspaceSnapshots.Copy(original));
            WorkspacePathRules.RequireSnapshot(copy.Files);
            WorkspaceConflictState.Drop(copy, path);
            await _drafts.SaveAsync(copy, loaded, cancellationToken);
            return copy.Version;
        }

        public async Task<IReadOnlyList<WorkspaceDiffEntry>> DiffAsync(string tenantId, string userId, WorkspaceDiffQuery query, CancellationToken cancellationToken = default)
        {
            var changes = await ChangesAsync(tenantId, userId, query, cancellationToken);
            var contents = await _blobs.GetManyAsync(tenantId, changes.SelectMany(c => new[] { c.Old?.Hash, c.New?.Hash }).Where(h => h is not null).Select(h => h!), cancellationToken);
            return [.. changes.Select(c => new WorkspaceDiffEntry(c.Path, c.Status,
                c.Old is null ? null : contents.GetValueOrDefault(c.Old.Hash),
                c.New is null ? null : contents.GetValueOrDefault(c.New.Hash)))];
        }

        public async Task<IReadOnlyList<WorkspaceDiffSummaryEntry>> DiffSummaryAsync(string tenantId, string userId, WorkspaceDiffQuery query, CancellationToken cancellationToken = default)
            => [.. (await ChangesAsync(tenantId, userId, query, cancellationToken)).Select(c => new WorkspaceDiffSummaryEntry(c.Path, c.Status))];

        private async Task<List<WorkspaceFileChange>> ChangesAsync(string tenantId, string userId, WorkspaceDiffQuery query, CancellationToken cancellationToken)
        {
            RequireUser(userId);
            ArgumentNullException.ThrowIfNull(query);
            if (!string.IsNullOrEmpty(query.Path)) WorkspacePathRules.Require(query.Path);
            IReadOnlyList<WorkspaceFileRef> from, to;
            if (string.IsNullOrEmpty(query.From) && string.IsNullOrEmpty(query.To))
            {
                var copy = await _drafts.LoadAsync(tenantId, userId, cancellationToken);
                from = await _drafts.FilesOfAsync(tenantId, copy.BaseCommitId, cancellationToken);
                to = copy.Files;
            }
            else
            {
                from = await SnapshotAsync(tenantId, userId, query.From, required: false, cancellationToken);
                to = await SnapshotAsync(tenantId, userId, query.To, required: true, cancellationToken);
            }

            return [.. WorkspaceSnapshots.Compare(from, to)
                .Where(c => c.Status != WorkspaceFileStatus.Unchanged && (string.IsNullOrEmpty(query.Path) || c.Path == query.Path))];
        }

        private async Task<IReadOnlyList<WorkspaceFileRef>> SnapshotAsync(string tenantId, string userId, string? id, bool required, CancellationToken cancellationToken)
            => id == DraftId
                ? (await _drafts.LoadAsync(tenantId, userId, cancellationToken)).Files
                : await _drafts.FilesOfAsync(tenantId, id, cancellationToken, required);

        public async Task<long> RestoreAsync(string tenantId, string userId, string commitId, string? path, long expectedVersion, CancellationToken cancellationToken = default)
        {
            RequireUser(userId);
            var source = await _drafts.FilesOfAsync(tenantId, commitId, cancellationToken, required: true);
            var copy = await _drafts.LoadForChangeAsync(tenantId, userId, expectedVersion, cancellationToken);
            if (string.IsNullOrEmpty(path))
            {
                copy.Files = [.. source.Select(WorkspaceSnapshots.Copy)];
                WorkspaceConflictState.Clear(copy);
            }
            else
            {
                WorkspacePathRules.Require(path);
                copy.Files.RemoveAll(f => f.Path == path);
                var file = source.FirstOrDefault(f => f.Path == path);
                if (file is not null) copy.Files.Add(WorkspaceSnapshots.Copy(file));
                WorkspaceConflictState.Drop(copy, path);
            }
            await _drafts.SaveAsync(copy, expectedVersion, cancellationToken);
            return copy.Version;
        }

        internal static void RequireUser(string? userId)
        {
            if (string.IsNullOrEmpty(userId)) throw FunctionAppException.Unauthorized();
        }
    }
}
