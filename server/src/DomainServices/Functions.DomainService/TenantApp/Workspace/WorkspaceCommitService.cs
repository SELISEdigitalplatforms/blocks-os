using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>Commits, history and the 3-way merge when the head moved since the working copy's base.</summary>
    public interface IWorkspaceCommitService
    {
        Task<WorkspaceCommitResult> CommitAsync(string tenantId, string userId, string? email, string message, long expectedVersion, CancellationToken cancellationToken = default);
        /// <summary>Newest first; with <paramref name="path"/>, only the commits that added, changed or deleted that file.</summary>
        Task<(IReadOnlyList<WorkspaceCommitView> Items, long Total)> GetHistoryAsync(string tenantId, int page, int size, string? path, CancellationToken cancellationToken = default);
        Task<WorkspaceCommitView> GetAsync(string tenantId, string commitId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IWorkspaceCommitService"/>
    public sealed class WorkspaceCommitService : IWorkspaceCommitService
    {
        public const int MaxMessageLength = 500;
        private const int MaxHeadTries = 3;
        private const int MaxPathHistoryScan = 2000;

        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly IWorkingCopyRepository _copies;
        private readonly ILogger<WorkspaceCommitService> _logger;

        public WorkspaceCommitService(IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies, ILogger<WorkspaceCommitService> logger)
        {
            _blobs = blobs;
            _commits = commits;
            _copies = copies;
            _logger = logger;
        }

        public async Task<WorkspaceCommitResult> CommitAsync(string tenantId, string userId, string? email, string message, long expectedVersion, CancellationToken cancellationToken = default)
        {
            WorkspaceService.RequireUser(userId);
            message = (message ?? string.Empty).Trim();
            if (message.Length == 0 || message.Length > MaxMessageLength) throw FunctionAppException.BadRequest($"A commit message is 1 to {MaxMessageLength} characters.");

            var copy = await _copies.GetAsync(tenantId, userId, cancellationToken)
                ?? throw FunctionAppException.BadRequest("There is nothing to commit.");
            if (copy.Version != expectedVersion) throw FunctionAppException.Conflict("The working copy changed since you loaded it; reload and try again.");
            await RequireResolvedAsync(tenantId, copy, cancellationToken);

            for (var attempt = 1; attempt <= MaxHeadTries; attempt++)
            {
                var head = await _commits.GetHeadAsync(tenantId, cancellationToken);
                IReadOnlyList<WorkspaceFileRef> files = copy.Files;
                if (copy.BaseCommitId != head?.CommitId)
                {
                    var merge = await MergeAsync(tenantId, copy.BaseCommitId, head?.CommitId, copy.Files, cancellationToken);
                    if (merge.Conflicts.Count > 0) return await KeepConflictsAsync(copy, head?.CommitId, merge, cancellationToken);
                    files = merge.Files;
                }

                var headFiles = await FilesOfAsync(tenantId, head?.CommitId, cancellationToken);
                if (WorkspaceSnapshots.Same(files, headFiles)) throw FunctionAppException.BadRequest("There are no changes to commit.");
                WorkspacePathRules.RequireSnapshot(files);

                var commit = NewCommit(copy, head?.CommitId, (userId, email, message), files);
                await _commits.InsertAsync(commit, cancellationToken);
                if (await _commits.MoveHeadAsync(tenantId, commit.Id, head?.Version ?? 0, cancellationToken))
                {
                    return await FinishAsync(copy, commit, cancellationToken);
                }

                // Another commit moved the head first: drop this one and merge on top of the new head.
                await _commits.DeleteAsync(tenantId, commit.Id, CancellationToken.None);
                _logger.LogInformation("Workspace commit of tenant {TenantId} lost the head race (try {Attempt}); merging again", tenantId, attempt);
            }

            throw FunctionAppException.Conflict("Others are committing right now; try again.");
        }

        public async Task<(IReadOnlyList<WorkspaceCommitView> Items, long Total)> GetHistoryAsync(string tenantId, int page, int size, string? path, CancellationToken cancellationToken = default)
        {
            page = Math.Max(0, page);
            size = Math.Clamp(size <= 0 ? 20 : size, 1, 100);
            if (string.IsNullOrEmpty(path))
            {
                var (items, total) = await _commits.GetHistoryAsync(tenantId, page, size, cancellationToken);
                return ([.. items.Select(View)], total);
            }

            WorkspacePathRules.Require(path);
            var touching = TouchingPath(await _commits.GetWithPathAsync(tenantId, path, MaxPathHistoryScan, cancellationToken));
            return ([.. touching.Skip(page * size).Take(size).Select(View)], touching.Count);
        }

        /// <summary>The commits whose entry of the path differs from their parent's (scanned commits only; older ones count as changed).</summary>
        internal static List<WorkspaceCommitEntity> TouchingPath(IReadOnlyList<WorkspaceCommitEntity> newestFirst)
        {
            var hashById = newestFirst.ToDictionary(c => c.Id, c => c.Files.FirstOrDefault()?.Hash, StringComparer.Ordinal);
            return [.. newestFirst.Where(c =>
            {
                var hash = hashById[c.Id];
                if (c.ParentId is null || !hashById.TryGetValue(c.ParentId, out var parentHash)) return hash is not null;
                return hash != parentHash;
            })];
        }

        public async Task<WorkspaceCommitView> GetAsync(string tenantId, string commitId, CancellationToken cancellationToken = default)
            => View(await _commits.GetAsync(tenantId, commitId, cancellationToken) ?? throw FunctionAppException.NotFound("No such commit."));

        private async Task RequireResolvedAsync(string tenantId, WorkingCopyEntity copy, CancellationToken cancellationToken)
        {
            if (copy.Conflicts.Count == 0) return;
            var files = copy.Files.Where(f => copy.Conflicts.Contains(f.Path)).ToList();
            var contents = await _blobs.GetManyAsync(tenantId, files.Select(f => f.Hash), cancellationToken);
            var open = files.Where(f => contents.TryGetValue(f.Hash, out var text) && ThreeWayMerge.HasMarkers(text)).Select(f => f.Path).ToList();
            if (open.Count > 0) throw new FunctionAppException(409, FunctionAppCodes.MergeConflict, "Resolve the conflict markers first: " + string.Join(", ", open));
        }

        private async Task<WorkspaceMergeResult> MergeAsync(string tenantId, string? baseId, string? headId, IReadOnlyList<WorkspaceFileRef> yours, CancellationToken cancellationToken)
        {
            var baseFiles = await FilesOfAsync(tenantId, baseId, cancellationToken);
            var theirs = await FilesOfAsync(tenantId, headId, cancellationToken);
            return await WorkspaceMerger.MergeAsync(baseFiles, theirs, yours,
                hashes => _blobs.GetManyAsync(tenantId, hashes, cancellationToken),
                content => _blobs.PutAsync(tenantId, content, cancellationToken));
        }

        private async Task<WorkspaceCommitResult> KeepConflictsAsync(WorkingCopyEntity copy, string? headId, WorkspaceMergeResult merge, CancellationToken cancellationToken)
        {
            var expected = copy.Version;
            copy.BaseCommitId = headId;
            copy.Files = [.. merge.Files];
            copy.Conflicts = [.. merge.Conflicts];
            if (!await _copies.SaveAsync(copy, expected, cancellationToken))
                throw FunctionAppException.Conflict("The working copy changed during the commit; reload and try again.");
            return new WorkspaceCommitResult(false, null, merge.Conflicts, copy.Version);
        }

        private async Task<WorkspaceCommitResult> FinishAsync(WorkingCopyEntity copy, WorkspaceCommitEntity commit, CancellationToken cancellationToken)
        {
            var expected = copy.Version;
            copy.BaseCommitId = commit.Id;
            copy.Files = [.. commit.Files.Select(WorkspaceSnapshots.Copy)];
            copy.Conflicts = [];
            // The commit stands even if the working copy was changed meanwhile; that change stays and shows as modified.
            var saved = await _copies.SaveAsync(copy, expected, cancellationToken);
            return new WorkspaceCommitResult(true, View(commit), [], saved ? copy.Version : expected);
        }

        private async Task<IReadOnlyList<WorkspaceFileRef>> FilesOfAsync(string tenantId, string? commitId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(commitId)) return [];
            return (await _commits.GetAsync(tenantId, commitId, cancellationToken))?.Files ?? throw FunctionAppException.NotFound("No such commit.");
        }

        private static WorkspaceCommitEntity NewCommit(WorkingCopyEntity copy, string? headId, (string UserId, string? Email, string Message) author, IReadOnlyList<WorkspaceFileRef> files) => new()
        {
            Id = Guid.NewGuid().ToString("N"),
            TenantId = copy.TenantId,
            ParentId = headId,
            MergeBaseId = copy.BaseCommitId != headId ? copy.BaseCommitId : null,
            AuthorId = author.UserId,
            AuthorEmail = author.Email,
            Message = author.Message,
            CreatedAt = DateTime.UtcNow,
            Files = [.. files.Select(WorkspaceSnapshots.Copy)],
        };

        private static WorkspaceCommitView View(WorkspaceCommitEntity c)
            => new(c.Id, c.ParentId, c.MergeBaseId, c.AuthorId, c.AuthorEmail, c.Message, c.CreatedAt, c.Files.Count);
    }
}
