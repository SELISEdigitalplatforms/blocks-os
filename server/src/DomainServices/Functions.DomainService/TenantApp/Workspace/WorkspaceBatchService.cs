namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// Many working-copy changes at once (rename a folder, save several files): all or nothing, one version bump.
    /// Each op follows the same rules as a single save or delete; a bad op answers 400 naming its index (<c>ops[3]: ...</c>).
    /// </summary>
    public interface IWorkspaceBatchService
    {
        Task<WorkspaceChangesResult> ApplyAsync(string tenantId, string userId, long expectedVersion, IReadOnlyList<WorkspaceChangeOp>? ops, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IWorkspaceBatchService"/>
    public sealed class WorkspaceBatchService : IWorkspaceBatchService
    {
        public const string PutOp = "put";
        public const string DeleteOp = "delete";
        public const string MoveOp = "move";
        public const int MaxOps = 200;
        public const int MaxBatchBytes = 2 * 1024 * 1024;

        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IWorkspaceFileChecker _checker;
        private readonly WorkspaceDrafts _drafts;

        public WorkspaceBatchService(IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies, IWorkspaceFileChecker checker)
        {
            _blobs = blobs;
            _checker = checker;
            _drafts = new WorkspaceDrafts(blobs, commits, copies);
        }

        /// <summary>A path of the batch result: a stored file, or new content not stored yet.</summary>
        private sealed record Entry(WorkspaceFileRef? Stored, string? NewContent);

        public async Task<WorkspaceChangesResult> ApplyAsync(string tenantId, string userId, long expectedVersion, IReadOnlyList<WorkspaceChangeOp>? ops, CancellationToken cancellationToken = default)
        {
            WorkspaceService.RequireUser(userId);
            var list = CheckShape(ops);
            var copy = await _drafts.LoadForChangeAsync(tenantId, userId, expectedVersion, cancellationToken);
            var state = copy.Files.ToDictionary(f => f.Path, f => new Entry(f, null), StringComparer.Ordinal);

            // Every op is checked before anything is stored: one bad op leaves the working copy as it was.
            for (var index = 0; index < list.Count; index++)
            {
                await ApplyOneAsync(tenantId, copy, state, list[index], index, cancellationToken);
            }

            var files = new List<WorkspaceFileRef>();
            var written = new List<(string Path, string Content)>();
            foreach (var (path, entry) in state.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                if (entry.NewContent is null)
                {
                    files.Add(new WorkspaceFileRef { Path = path, Hash = entry.Stored!.Hash, Size = entry.Stored.Size });
                    continue;
                }
                var hash = await _blobs.PutAsync(tenantId, entry.NewContent, cancellationToken);
                files.Add(new WorkspaceFileRef { Path = path, Hash = hash, Size = WorkspacePathRules.SizeOf(entry.NewContent) });
                written.Add((path, entry.NewContent));
            }
            WorkspacePathRules.RequireSnapshot(files);
            copy.Files = files;
            await _drafts.SaveAsync(copy, expectedVersion, cancellationToken);
            return new WorkspaceChangesResult(copy.Version, await CheckAsync(tenantId, written, cancellationToken));
        }

        /// <summary>Count, total size, op names, paths, file sizes and settings: everything that needs no stored data.</summary>
        internal static IReadOnlyList<WorkspaceChangeOp> CheckShape(IReadOnlyList<WorkspaceChangeOp>? ops)
        {
            if (ops is null || ops.Count == 0 || ops.Count > MaxOps) throw FunctionAppException.BadRequest($"A batch holds 1 to {MaxOps} ops.");
            if (ops.Sum(o => (long)WorkspacePathRules.SizeOf(o?.Content ?? string.Empty)) > MaxBatchBytes)
                throw new FunctionAppException(413, FunctionAppCodes.TooLarge, "A batch carries at most 2 MiB of content.");
            for (var index = 0; index < ops.Count; index++)
            {
                var problem = OpProblem(ops[index]);
                if (problem is not null) throw Bad(index, problem);
            }
            return ops;
        }

        internal static string? OpProblem(WorkspaceChangeOp? op)
        {
            if (op is null || op.Op is not (PutOp or DeleteOp or MoveOp)) return "op is put, delete or move.";
            // Put writes (strict depth); delete and the source of a move touch an existing file (old-depth files stay manageable).
            var pathProblem = op.Op == PutOp ? WorkspacePathRules.Problem(op.Path) : WorkspacePathRules.ProblemExisting(op.Path);
            if (pathProblem is not null) return pathProblem;
            if (op.Op == PutOp)
            {
                var content = op.Content ?? string.Empty;
                if (WorkspacePathRules.SizeOf(content) > WorkspacePathRules.MaxFileBytes) return WorkspacePathRules.FileTooLargeMessage;
                return WorkspaceSettings.Problem(op.Path!, content);
            }
            if (op.Op == MoveOp)
            {
                if (op.To == op.Path) return "to is a different path.";
                return WorkspacePathRules.Problem(op.To) is { } toProblem ? "to: " + toProblem : null;
            }
            return null;
        }

        private async Task ApplyOneAsync(string tenantId, WorkingCopyEntity copy, Dictionary<string, Entry> state, WorkspaceChangeOp op, int index, CancellationToken cancellationToken)
        {
            var path = op.Path!;
            switch (op.Op)
            {
                case PutOp:
                    var content = op.Content ?? string.Empty;
                    state[path] = new Entry(null, content);
                    if (!ThreeWayMerge.HasMarkers(content)) WorkspaceConflictState.Drop(copy, path);
                    break;
                case DeleteOp:
                    if (!state.Remove(path)) throw Bad(index, $"No such file '{path}'.");
                    WorkspaceConflictState.Drop(copy, path);
                    break;
                default:
                    if (!state.Remove(path, out var moved)) throw Bad(index, $"No such file '{path}'.");
                    if (state.ContainsKey(op.To!)) throw Bad(index, $"'{op.To}' already exists.");
                    await RequireSettingsAsync(tenantId, op.To!, moved, index, cancellationToken);
                    state[op.To!] = moved;
                    WorkspaceConflictState.Drop(copy, path);
                    break;
            }
        }

        /// <summary>A file moved into <c>.blocks/</c> must be a valid settings file there.</summary>
        private async Task RequireSettingsAsync(string tenantId, string to, Entry moved, int index, CancellationToken cancellationToken)
        {
            if (!to.StartsWith(WorkspacePathRules.SettingsFolder, StringComparison.Ordinal)) return;
            var content = moved.NewContent;
            if (content is null)
            {
                var stored = await _blobs.GetManyAsync(tenantId, [moved.Stored!.Hash], cancellationToken);
                content = stored.GetValueOrDefault(moved.Stored.Hash) ?? string.Empty;
            }
            var problem = WorkspaceSettings.Problem(to, content);
            if (problem is not null) throw Bad(index, problem);
        }

        private async Task<IReadOnlyList<WorkspaceCheckFinding>> CheckAsync(string tenantId, List<(string Path, string Content)> written, CancellationToken cancellationToken)
        {
            var findings = new List<WorkspaceCheckFinding>();
            foreach (var (path, content) in written.Where(w => WorkspacePathRules.IsSource(w.Path)))
            {
                findings.AddRange(await _checker.CheckAsync(tenantId, path, content, cancellationToken));
            }
            return findings;
        }

        private static FunctionAppException Bad(int index, string problem) => FunctionAppException.BadRequest($"ops[{index}]: {problem}");
    }
}
