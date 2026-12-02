using Functions.DomainService.TenantApp.Scans;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>Commits, history, restoring an old version and the 3-way merge when the head moved since the working copy's base.</summary>
    public interface IWorkspaceCommitService
    {
        /// <summary>The message is optional (0 to 500 characters; none is stored as an empty text).</summary>
        Task<WorkspaceCommitResult> CommitAsync(string tenantId, string userId, string? email, string? message, long expectedVersion, CancellationToken cancellationToken = default);

        /// <summary>
        /// A new commit on the head whose files are exactly those of <paramref name="commitId"/>. Other users' working
        /// copies are not touched; the caller's copy moves to the new commit when it has no changes. 404 unknown
        /// commit, 400 when it is the head already.
        /// </summary>
        Task<WorkspaceCommitResult> RestoreVersionAsync(string tenantId, string userId, string? email, string commitId, string? message, CancellationToken cancellationToken = default);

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
        private const string NoSuchCommit = "No such commit.";

        private readonly IWorkspaceCommitRepository _commits;
        private readonly IWorkingCopyRepository _copies;
        private readonly ILogger<WorkspaceCommitService> _logger;
        private readonly WorkspaceDrafts _drafts;
        private readonly WorkspaceMergeSteps _merge;
        private readonly IFunctionAppCodeScanService _scans;

        public WorkspaceCommitService(
            IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies, IFunctionAppCodeScanService scans, ILogger<WorkspaceCommitService> logger)
        {
            _scans = scans;
            _commits = commits;
            _copies = copies;
            _logger = logger;
            _drafts = new WorkspaceDrafts(blobs, commits, copies);
            _merge = new WorkspaceMergeSteps(blobs, _drafts);
        }

        public async Task<WorkspaceCommitResult> CommitAsync(string tenantId, string userId, string? email, string? message, long expectedVersion, CancellationToken cancellationToken = default)
        {
            WorkspaceService.RequireUser(userId);
            var text = MessageOf(message);

            var copy = await _copies.GetAsync(tenantId, userId, cancellationToken)
                ?? throw FunctionAppException.BadRequest("There is nothing to commit.");
            if (copy.Version != expectedVersion) throw FunctionAppException.Conflict("The working copy changed since you loaded it; reload and try again.");
            await _merge.RequireResolvedAsync(tenantId, copy, cancellationToken);

            for (var attempt = 1; attempt <= MaxHeadTries; attempt++)
            {
                var head = await _commits.GetHeadAsync(tenantId, cancellationToken);
                IReadOnlyList<WorkspaceFileRef> files = copy.Files;
                if (copy.BaseCommitId != head?.CommitId)
                {
                    var merge = await _merge.MergeAsync(tenantId, copy.BaseCommitId, head?.CommitId, copy.Files, cancellationToken);
                    if (merge.Result.Conflicts.Count > 0) return await KeepConflictsAsync(copy, head?.CommitId, merge, cancellationToken);
                    files = merge.Result.Files;
                }

                var headFiles = await _drafts.FilesOfAsync(tenantId, head?.CommitId, cancellationToken);
                if (WorkspaceSnapshots.Same(files, headFiles)) throw FunctionAppException.BadRequest("There are no changes to commit.");
                WorkspacePathRules.RequireSnapshot(files);

                var mergeBase = copy.BaseCommitId != head?.CommitId ? copy.BaseCommitId : null;
                var commit = NewCommit(tenantId, head?.CommitId, mergeBase, (userId, email, text), files);
                if (await TryMoveHeadAsync(commit, head, attempt, cancellationToken)) return await FinishAsync(copy, commit, await ScanAsync(commit), cancellationToken);
            }

            throw FunctionAppException.Conflict("Others are committing right now; try again.");
        }

        public async Task<WorkspaceCommitResult> RestoreVersionAsync(string tenantId, string userId, string? email, string commitId, string? message, CancellationToken cancellationToken = default)
        {
            WorkspaceService.RequireUser(userId);
            if (string.IsNullOrEmpty(commitId)) throw FunctionAppException.BadRequest("A commit id is required.");
            var text = MessageOf(message);
            var target = await _commits.GetAsync(tenantId, commitId, cancellationToken) ?? throw FunctionAppException.NotFound(NoSuchCommit);
            if (text.Length == 0) text = "Restore version " + target.Id[..Math.Min(8, target.Id.Length)];

            for (var attempt = 1; attempt <= MaxHeadTries; attempt++)
            {
                var head = await _commits.GetHeadAsync(tenantId, cancellationToken);
                if (head?.CommitId == target.Id) throw FunctionAppException.BadRequest("This version is already the head.");

                var commit = NewCommit(tenantId, head?.CommitId, null, (userId, email, text), target.Files);
                if (await TryMoveHeadAsync(commit, head, attempt, cancellationToken)) return await MoveCleanCopyAsync(tenantId, userId, commit, await ScanAsync(commit), cancellationToken);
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
                return (await WithScanStatusAsync(tenantId, items, cancellationToken), total);
            }

            WorkspacePathRules.Require(path);
            var touching = TouchingPath(await _commits.GetWithPathAsync(tenantId, path, MaxPathHistoryScan, cancellationToken));
            return (await WithScanStatusAsync(tenantId, [.. touching.Skip(page * size).Take(size)], cancellationToken), touching.Count);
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
        {
            var commit = await _commits.GetAsync(tenantId, commitId, cancellationToken) ?? throw FunctionAppException.NotFound(NoSuchCommit);
            return (await WithScanStatusAsync(tenantId, [commit], cancellationToken))[0];
        }

        /// <summary>The page's commits with the status of their code check (one read for the page).</summary>
        private async Task<IReadOnlyList<WorkspaceCommitView>> WithScanStatusAsync(string tenantId, IReadOnlyList<WorkspaceCommitEntity> items, CancellationToken cancellationToken)
        {
            var statuses = await _scans.GetStatusesAsync(tenantId, [.. items.Select(c => c.Id)], cancellationToken);
            return [.. items.Select(c => View(c, statuses.GetValueOrDefault(c.Id)))];
        }

        /// <summary>Asks the code check of a new commit; never fails the commit (and is not cut by a closed request).</summary>
        private Task<string?> ScanAsync(WorkspaceCommitEntity commit) => _scans.RequestAsync(commit.TenantId, commit.AuthorId, commit.Id, CancellationToken.None);

        private static string MessageOf(string? message)
        {
            var text = (message ?? string.Empty).Trim();
            return text.Length <= MaxMessageLength ? text : throw FunctionAppException.BadRequest($"A commit message is at most {MaxMessageLength} characters.");
        }

        /// <summary>Stores the commit and moves the head with compare-and-swap; when another commit won, drops this one (false).</summary>
        private async Task<bool> TryMoveHeadAsync(WorkspaceCommitEntity commit, WorkspaceHeadEntity? head, int attempt, CancellationToken cancellationToken)
        {
            await _commits.InsertAsync(commit, cancellationToken);
            if (await _commits.MoveHeadAsync(commit.TenantId, commit.Id, head?.Version ?? 0, cancellationToken)) return true;

            await _commits.DeleteAsync(commit.TenantId, commit.Id, CancellationToken.None);
            _logger.LogInformation("Workspace commit of tenant {TenantId} lost the head race (try {Attempt}); trying again", commit.TenantId, attempt);
            return false;
        }

        private async Task<WorkspaceCommitResult> KeepConflictsAsync(WorkingCopyEntity copy, string? headId, WorkspaceMergeOutcome merge, CancellationToken cancellationToken)
        {
            var expected = copy.Version;
            WorkspaceMergeSteps.Apply(copy, headId, merge);
            if (!await _copies.SaveAsync(copy, expected, cancellationToken))
                throw FunctionAppException.Conflict("The working copy changed during the commit; reload and try again.");
            return new WorkspaceCommitResult(false, null, merge.Result.Conflicts, copy.Version);
        }

        private async Task<WorkspaceCommitResult> FinishAsync(WorkingCopyEntity copy, WorkspaceCommitEntity commit, string? scanStatus, CancellationToken cancellationToken)
        {
            var expected = copy.Version;
            copy.BaseCommitId = commit.Id;
            copy.Files = [.. commit.Files.Select(WorkspaceSnapshots.Copy)];
            WorkspaceConflictState.Clear(copy);
            // The commit stands even if the working copy was changed meanwhile; that change stays and shows as modified.
            var saved = await _copies.SaveAsync(copy, expected, cancellationToken);
            return new WorkspaceCommitResult(true, View(commit, scanStatus), [], saved ? copy.Version : expected);
        }

        /// <summary>After a restore: the caller's copy follows the new head when it has no changes; a copy with changes stays (it shows as behind).</summary>
        private async Task<WorkspaceCommitResult> MoveCleanCopyAsync(string tenantId, string userId, WorkspaceCommitEntity commit, string? scanStatus, CancellationToken cancellationToken)
        {
            var copy = await _copies.GetAsync(tenantId, userId, cancellationToken);
            if (copy is null) return new WorkspaceCommitResult(true, View(commit, scanStatus), [], 0);
            var baseFiles = await _drafts.FilesOfAsync(tenantId, copy.BaseCommitId, cancellationToken);
            if (copy.Conflicts.Count > 0 || !WorkspaceSnapshots.Same(copy.Files, baseFiles)) return new WorkspaceCommitResult(true, View(commit, scanStatus), [], copy.Version);
            return await FinishAsync(copy, commit, scanStatus, cancellationToken);
        }

        private static WorkspaceCommitEntity NewCommit(string tenantId, string? parentId, string? mergeBaseId, (string UserId, string? Email, string Message) author, IReadOnlyList<WorkspaceFileRef> files) => new()
        {
            Id = Guid.NewGuid().ToString("N"),
            TenantId = tenantId,
            ParentId = parentId,
            MergeBaseId = mergeBaseId,
            AuthorId = author.UserId,
            AuthorEmail = author.Email,
            Message = author.Message,
            CreatedAt = DateTime.UtcNow,
            Files = [.. files.Select(WorkspaceSnapshots.Copy)],
        };

        private static WorkspaceCommitView View(WorkspaceCommitEntity c, string? scanStatus = null)
            => new(c.Id, c.ParentId, c.MergeBaseId, c.AuthorId, c.AuthorEmail, c.Message, c.CreatedAt, c.Files.Count, scanStatus);
    }
}
