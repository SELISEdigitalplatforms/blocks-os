using Functions.DomainService.TenantApp.Access;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>A file an import writes with conflict markers, and the hashes of its sides (null = absent on that side).</summary>
    public sealed record WorkspaceImportConflict(string Path, string? BaseHash, string? TheirsHash, string? YoursHash);

    /// <summary>Many draft changes of an import at once: puts, deletes and the files left with conflict markers.</summary>
    public sealed record WorkspaceImportChanges(
        IReadOnlyDictionary<string, string> Puts, IReadOnlyList<string> Deletes, IReadOnlyList<WorkspaceImportConflict> Conflicts);

    /// <summary>
    /// Writes an import into a draft in one step with the rules of a normal save: each file is checked like a batch put
    /// (path, size, settings shape), function settings with <c>access.resource</c> register their IAM permission first,
    /// the snapshot limits hold, and the draft is saved with compare-and-swap on the reviewed version. Files written with
    /// conflict markers become draft conflicts (the merge editor shows their sides; a commit is refused until fixed).
    /// No limit on the number of changes other than the workspace limits: an import may touch every file.
    /// </summary>
    public interface IWorkspaceImportWriter
    {
        /// <summary>False when the draft is no longer at <paramref name="expectedVersion"/> (nothing written then).</summary>
        Task<(bool Saved, WorkspaceChangesResult Result)> WriteAsync(
            string tenantId, string userId, long expectedVersion, WorkspaceImportChanges changes, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IWorkspaceImportWriter"/>
    public sealed class WorkspaceImportWriter : IWorkspaceImportWriter
    {
        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IWorkingCopyRepository _copies;
        private readonly IWorkspaceFileChecker _checker;
        private readonly IFunctionPermissionService? _permissions;
        private readonly WorkspaceDrafts _drafts;

        /// <param name="permissions">Registers the IAM permission of a function's <c>access.resource</c>; null = none (tests).</param>
        public WorkspaceImportWriter(
            IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies, IWorkspaceFileChecker checker, IFunctionPermissionService? permissions = null)
        {
            _blobs = blobs;
            _copies = copies;
            _checker = checker;
            _permissions = permissions;
            _drafts = new WorkspaceDrafts(blobs, commits, copies);
        }

        public async Task<(bool Saved, WorkspaceChangesResult Result)> WriteAsync(
            string tenantId, string userId, long expectedVersion, WorkspaceImportChanges changes, CancellationToken cancellationToken = default)
        {
            WorkspaceService.RequireUser(userId);
            ArgumentNullException.ThrowIfNull(changes);
            foreach (var (path, content) in changes.Puts)
            {
                var problem = WorkspaceBatchService.OpProblem(new WorkspaceChangeOp(WorkspaceBatchService.PutOp, path, content));
                if (problem is not null) throw FunctionAppException.BadRequest($"{path}: {problem}");
            }

            var copy = await _drafts.LoadAsync(tenantId, userId, cancellationToken);
            if (copy.Version != expectedVersion) return (false, new WorkspaceChangesResult(copy.Version, []));
            var files = WorkspaceSnapshots.ByPath(copy.Files);
            foreach (var path in changes.Deletes) files.Remove(path);
            foreach (var (path, content) in changes.Puts.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                await RegisterPermissionAsync(tenantId, userId, path, content, files.GetValueOrDefault(path), cancellationToken);
                files[path] = new WorkspaceFileRef { Path = path, Hash = await _blobs.PutAsync(tenantId, content, cancellationToken), Size = WorkspacePathRules.SizeOf(content) };
            }
            copy.Files = [.. files.Values.OrderBy(f => f.Path, StringComparer.Ordinal)];
            WorkspacePathRules.RequireSnapshot(copy.Files);
            MarkConflicts(copy, changes);

            if (!await _copies.SaveAsync(copy, expectedVersion, cancellationToken)) return (false, new WorkspaceChangesResult(expectedVersion, []));
            return (true, new WorkspaceChangesResult(copy.Version, await CheckAsync(tenantId, changes.Puts, cancellationToken)));
        }

        /// <summary>Touched paths leave the old conflict list; files written with markers join it with their sides.</summary>
        private static void MarkConflicts(WorkingCopyEntity copy, WorkspaceImportChanges changes)
        {
            foreach (var path in changes.Puts.Keys.Concat(changes.Deletes)) WorkspaceConflictState.Drop(copy, path);
            var open = changes.Conflicts.Where(c => changes.Puts.TryGetValue(c.Path, out var text) && ThreeWayMerge.HasMarkers(text)).ToList();
            if (open.Count == 0) return;
            foreach (var conflict in open)
            {
                copy.Conflicts.Add(conflict.Path);
                copy.ConflictSides.Add(new WorkspaceConflictSide { Path = conflict.Path, BaseHash = conflict.BaseHash, TheirsHash = conflict.TheirsHash, YoursHash = conflict.YoursHash });
            }
            copy.ConflictBaseCommitId = copy.BaseCommitId;
        }

        /// <summary>Same rule as a single save: a function settings file with <c>access.resource</c> has its permission before it is stored.</summary>
        private async Task RegisterPermissionAsync(string tenantId, string userId, string path, string content, WorkspaceFileRef? old, CancellationToken cancellationToken)
        {
            if (_permissions is null || WorkspaceAccessRules.ResourceOf(content) is null) return;
            var functionId = FunctionResourceUsage.FunctionIdOfSettings(path);
            if (functionId is null) return;
            var oldContent = old is null ? null : (await _blobs.GetManyAsync(tenantId, [old.Hash], cancellationToken)).GetValueOrDefault(old.Hash);
            await _permissions.RegisterAsync(new FunctionSettingsSave(tenantId, userId, functionId, oldContent, content), cancellationToken);
        }

        private async Task<IReadOnlyList<WorkspaceCheckFinding>> CheckAsync(string tenantId, IReadOnlyDictionary<string, string> puts, CancellationToken cancellationToken)
        {
            var findings = new List<WorkspaceCheckFinding>();
            foreach (var (path, content) in puts.Where(p => WorkspacePathRules.IsSource(p.Key)))
            {
                findings.AddRange(await _checker.CheckAsync(tenantId, path, content, cancellationToken));
            }
            return findings;
        }
    }
}
