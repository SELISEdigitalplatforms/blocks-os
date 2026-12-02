namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>The merged file list and the paths that kept conflict markers.</summary>
    public sealed record WorkspaceMergeResult(IReadOnlyList<WorkspaceFileRef> Files, IReadOnlyList<string> Conflicts);

    /// <summary>
    /// Merges three snapshots per path: base (the working copy's base), theirs (the head) and yours (the working copy).
    /// A path changed on one side takes that side; changed the same way on both, once; changed differently on both,
    /// a text 3-way merge. Deleted on one side and changed on the other: the changed file is kept and marked as a
    /// conflict, so nothing is lost silently.
    /// </summary>
    public static class WorkspaceMerger
    {
        public static async Task<WorkspaceMergeResult> MergeAsync(
            IReadOnlyList<WorkspaceFileRef> baseFiles,
            IReadOnlyList<WorkspaceFileRef> theirs,
            IReadOnlyList<WorkspaceFileRef> yours,
            Func<IEnumerable<string>, Task<IReadOnlyDictionary<string, string>>> load,
            Func<string, Task<string>> store)
        {
            ArgumentNullException.ThrowIfNull(load);
            ArgumentNullException.ThrowIfNull(store);
            var b = WorkspaceSnapshots.ByPath(baseFiles);
            var t = WorkspaceSnapshots.ByPath(theirs);
            var y = WorkspaceSnapshots.ByPath(yours);
            var paths = b.Keys.Union(t.Keys, StringComparer.Ordinal).Union(y.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

            var result = new List<WorkspaceFileRef>();
            var conflicts = new List<string>();
            var textMerges = new List<string>();
            foreach (var path in paths)
            {
                var (baseHash, theirHash, yourHash) = (b.GetValueOrDefault(path)?.Hash, t.GetValueOrDefault(path)?.Hash, y.GetValueOrDefault(path)?.Hash);
                if (theirHash == yourHash || yourHash == baseHash) AddIfPresent(result, t.GetValueOrDefault(path));
                else if (theirHash == baseHash) AddIfPresent(result, y.GetValueOrDefault(path));
                else if (theirHash is null || yourHash is null)
                {
                    AddIfPresent(result, y.GetValueOrDefault(path) ?? t.GetValueOrDefault(path));
                    conflicts.Add(path);
                }
                else textMerges.Add(path);
            }

            if (textMerges.Count > 0) await MergeTextsAsync(textMerges, (b, t, y), load, store, result, conflicts);

            return new WorkspaceMergeResult([.. result.OrderBy(f => f.Path, StringComparer.Ordinal)], [.. conflicts.Order(StringComparer.Ordinal)]);
        }

        private static async Task MergeTextsAsync(
            List<string> paths,
            (Dictionary<string, WorkspaceFileRef> Base, Dictionary<string, WorkspaceFileRef> Theirs, Dictionary<string, WorkspaceFileRef> Yours) sides,
            Func<IEnumerable<string>, Task<IReadOnlyDictionary<string, string>>> load,
            Func<string, Task<string>> store,
            List<WorkspaceFileRef> result,
            List<string> conflicts)
        {
            var (b, t, y) = sides;
            var hashes = paths.SelectMany(p => new[] { b.GetValueOrDefault(p)?.Hash, t[p].Hash, y[p].Hash }).Where(h => h is not null).Select(h => h!);
            var contents = await load(hashes);
            foreach (var path in paths)
            {
                var baseText = b.GetValueOrDefault(path) is { } baseFile ? contents.GetValueOrDefault(baseFile.Hash) : string.Empty;
                var merged = ThreeWayMerge.Merge(baseText, contents.GetValueOrDefault(y[path].Hash), contents.GetValueOrDefault(t[path].Hash));
                var hash = await store(merged.Text);
                result.Add(new WorkspaceFileRef { Path = path, Hash = hash, Size = WorkspacePathRules.SizeOf(merged.Text) });
                if (merged.HasConflicts) conflicts.Add(path);
            }
        }

        private static void AddIfPresent(List<WorkspaceFileRef> files, WorkspaceFileRef? file)
        {
            if (file is not null) files.Add(WorkspaceSnapshots.Copy(file));
        }
    }
}
