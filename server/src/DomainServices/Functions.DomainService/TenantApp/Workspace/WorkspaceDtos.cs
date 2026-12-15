namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>Status of a file against the base commit (or between two commits).</summary>
    public static class WorkspaceFileStatus
    {
        public const string Unchanged = "unchanged";
        public const string Added = "added";
        public const string Modified = "modified";
        public const string Deleted = "deleted";
    }

    public sealed record WorkspaceFileView(string Path, string Hash, int Size, string Status);

    /// <summary>
    /// A user's working copy. <c>Behind</c>: someone committed after the base (the next commit merges).
    /// <c>Notice</c>: <c>HEAD_COMMIT_MISSING</c> or <c>BASE_COMMIT_MISSING</c> when a stored commit was missing and the
    /// draft was started or moved from what exists; null otherwise.
    /// </summary>
    public sealed record WorkingCopyView(
        string? BaseCommitId, string? HeadCommitId, long Version, bool Behind,
        IReadOnlyList<WorkspaceFileView> Files, IReadOnlyList<string> Conflicts, string? Notice = null);

    public sealed record WorkspaceFileContent(string Path, string Hash, string Content);

    /// <summary>A finding of the on-save check (shown, never blocks the save; the build blocks).</summary>
    public sealed record WorkspaceCheckFinding(string Code, string Where, string Message, string Fix);

    public sealed record WorkspaceSaveResult(long Version, string Hash, IReadOnlyList<WorkspaceCheckFinding> Findings);

    public sealed record WorkspaceDiffEntry(string Path, string Status, string? OldContent, string? NewContent);

    public sealed record WorkspaceDiffSummaryEntry(string Path, string Status);

    /// <summary>What to compare: <c>From</c>/<c>To</c> are commit ids or <c>draft</c>; both empty = working copy against its base. <c>Path</c> limits it to one file.</summary>
    public sealed record WorkspaceDiffQuery(string? From = null, string? To = null, string? Path = null);

    /// <summary>One change of a batch: <c>put</c> (path, content), <c>delete</c> (path) or <c>move</c> (path, to).</summary>
    public sealed record WorkspaceChangeOp(string? Op, string? Path, string? Content = null, string? To = null);

    /// <summary>The answer of a batch: the new working copy version and the on-save findings of every put source file.</summary>
    public sealed record WorkspaceChangesResult(long Version, IReadOnlyList<WorkspaceCheckFinding> Findings);

    /// <summary>The answer of "update from head": the working copy version and the paths left with conflicts.</summary>
    public sealed record WorkspaceUpdateResult(long Version, IReadOnlyList<string> Conflicts);

    /// <summary>
    /// The three sides of one conflict plus the current (merged) file; a null side = the file is absent there.
    /// <c>BaseCommitId</c> is the common ancestor, <c>TheirsCommitId</c> the head the merge took in.
    /// </summary>
    public sealed record WorkspaceConflictView(
        string Path, string? BaseCommitId, string? TheirsCommitId, string? Base, string? Theirs, string? Yours, string? Merged);

    /// <summary>A saved version. Its early code check runs in the console against the Function BE (not stored by OS).</summary>
    public sealed record WorkspaceCommitView(
        string Id, string? ParentId, string? MergeBaseId, string AuthorId, string? AuthorEmail, string Message, DateTime CreatedAt, int FileCount);

    /// <summary>
    /// The answer of a commit. <c>Committed</c> false = the head moved and both sides changed the same lines: the
    /// working copy now holds the merge result with conflict markers in <c>Conflicts</c>; fix them and commit again.
    /// </summary>
    public sealed record WorkspaceCommitResult(bool Committed, WorkspaceCommitView? Commit, IReadOnlyList<string> Conflicts, long Version);

    /// <summary>The on-save hook (SAST). The builder's check (<c>sastCheckFile</c>) is a library call, not an HTTP API, so the default finds nothing.</summary>
    public interface IWorkspaceFileChecker
    {
        Task<IReadOnlyList<WorkspaceCheckFinding>> CheckAsync(string tenantId, string path, string content, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IWorkspaceFileChecker"/>
    public sealed class NoWorkspaceFileChecker : IWorkspaceFileChecker
    {
        public Task<IReadOnlyList<WorkspaceCheckFinding>> CheckAsync(string tenantId, string path, string content, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<WorkspaceCheckFinding>>([]);
    }
}
