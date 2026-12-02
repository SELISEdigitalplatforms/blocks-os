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

    /// <summary>A user's working copy. <c>Behind</c>: someone committed after the base (the next commit merges).</summary>
    public sealed record WorkingCopyView(
        string? BaseCommitId, string? HeadCommitId, long Version, bool Behind,
        IReadOnlyList<WorkspaceFileView> Files, IReadOnlyList<string> Conflicts);

    public sealed record WorkspaceFileContent(string Path, string Hash, string Content);

    /// <summary>A finding of the on-save check (shown, never blocks the save; the build blocks).</summary>
    public sealed record WorkspaceCheckFinding(string Code, string Where, string Message, string Fix);

    public sealed record WorkspaceSaveResult(long Version, string Hash, IReadOnlyList<WorkspaceCheckFinding> Findings);

    public sealed record WorkspaceDiffEntry(string Path, string Status, string? OldContent, string? NewContent);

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
