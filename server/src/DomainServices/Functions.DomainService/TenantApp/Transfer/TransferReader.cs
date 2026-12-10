using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>A user's draft with the contents of its files and of its base (the default files when nothing was committed).</summary>
    public sealed record TransferDraft(WorkingCopyEntity Copy, IReadOnlyDictionary<string, string> Files, IReadOnlyDictionary<string, string> Base);

    /// <summary>Reads what export and import compare: a draft, a commit's files, contents by hash, version numbers.</summary>
    public interface ITransferReader
    {
        Task<TransferDraft> LoadDraftAsync(string tenantId, string userId, CancellationToken cancellationToken = default);

        /// <summary>The commit, or 404 "No such saved version." (also for an id that is not a plain id).</summary>
        Task<WorkspaceCommitEntity> GetCommitAsync(string tenantId, string commitId, CancellationToken cancellationToken = default);

        /// <summary>The vN the console shows for the commit (commits made up to it).</summary>
        Task<int> NumberOfAsync(WorkspaceCommitEntity commit, CancellationToken cancellationToken = default);

        /// <summary>The newest saved versions of a project with their numbers (newest first).</summary>
        Task<IReadOnlyList<TransferVersionView>> NewestAsync(string tenantId, int size, CancellationToken cancellationToken = default);

        /// <summary>The contents of files by path; 503 when a stored content is missing.</summary>
        Task<IReadOnlyDictionary<string, string>> ContentsAsync(string tenantId, IReadOnlyList<WorkspaceFileRef> files, CancellationToken cancellationToken = default);

        /// <summary>Stores contents and returns their file references.</summary>
        Task<List<WorkspaceFileRef>> StoreAsync(string tenantId, IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken = default);

        /// <summary>409 while the draft still holds conflict markers of an earlier merge.</summary>
        Task RequireResolvedAsync(string tenantId, WorkingCopyEntity copy, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ITransferReader"/>
    public sealed class TransferReader : ITransferReader
    {
        private const int MaxCommitIdChars = 128;
        private const string NoSuchVersion = "No such saved version.";

        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly WorkspaceDrafts _drafts;
        private readonly WorkspaceMergeSteps _merge;

        public TransferReader(IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies)
        {
            _blobs = blobs;
            _commits = commits;
            _drafts = new WorkspaceDrafts(blobs, commits, copies);
            _merge = new WorkspaceMergeSteps(blobs, _drafts);
        }

        public async Task<TransferDraft> LoadDraftAsync(string tenantId, string userId, CancellationToken cancellationToken = default)
        {
            WorkspaceService.RequireUser(userId);
            var copy = await _drafts.LoadAsync(tenantId, userId, cancellationToken);
            var files = await ContentsAsync(tenantId, copy.Files, cancellationToken);
            IReadOnlyDictionary<string, string> baseFiles = copy.BaseCommitId is null
                ? WorkspaceDefaults.Files
                : await ContentsAsync(tenantId, await _drafts.FilesOfAsync(tenantId, copy.BaseCommitId, cancellationToken), cancellationToken);
            return new TransferDraft(copy, files, baseFiles);
        }

        public async Task<WorkspaceCommitEntity> GetCommitAsync(string tenantId, string commitId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(commitId) || commitId.Length > MaxCommitIdChars) throw FunctionAppException.NotFound(NoSuchVersion);
            return await _commits.GetAsync(tenantId, commitId, cancellationToken) ?? throw FunctionAppException.NotFound(NoSuchVersion);
        }

        public async Task<int> NumberOfAsync(WorkspaceCommitEntity commit, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(commit);
            return (int)Math.Max(1, await _commits.CountUpToAsync(commit.TenantId, commit.CreatedAt, cancellationToken));
        }

        public async Task<IReadOnlyList<TransferVersionView>> NewestAsync(string tenantId, int size, CancellationToken cancellationToken = default)
        {
            var (items, total) = await _commits.GetHistoryAsync(tenantId, 0, size, cancellationToken);
            return [.. items.Select((c, index) => new TransferVersionView(c.Id, (int)Math.Max(1, total - index), c.Message, c.AuthorEmail, c.CreatedAt))];
        }

        public async Task<IReadOnlyDictionary<string, string>> ContentsAsync(string tenantId, IReadOnlyList<WorkspaceFileRef> files, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(files);
            var contents = await _blobs.GetManyAsync(tenantId, files.Select(f => f.Hash), cancellationToken);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                result[file.Path] = contents.GetValueOrDefault(file.Hash) ?? throw FunctionAppException.Unavailable($"The content of '{file.Path}' is missing.");
            }
            return result;
        }

        public async Task<List<WorkspaceFileRef>> StoreAsync(string tenantId, IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(files);
            var refs = new List<WorkspaceFileRef>();
            foreach (var (path, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                refs.Add(new WorkspaceFileRef { Path = path, Hash = await _blobs.PutAsync(tenantId, content, cancellationToken), Size = WorkspacePathRules.SizeOf(content) });
            }
            return refs;
        }

        public Task RequireResolvedAsync(string tenantId, WorkingCopyEntity copy, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(copy);
            return _merge.RequireResolvedAsync(tenantId, copy, cancellationToken);
        }
    }
}
