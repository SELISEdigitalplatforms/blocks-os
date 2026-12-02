namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>One path compared between two snapshots.</summary>
    public sealed record WorkspaceFileChange(string Path, WorkspaceFileRef? Old, WorkspaceFileRef? New, string Status);

    /// <summary>Snapshot helpers (lists of path + hash).</summary>
    public static class WorkspaceSnapshots
    {
        public static WorkspaceFileRef Copy(WorkspaceFileRef file)
        {
            ArgumentNullException.ThrowIfNull(file);
            return new WorkspaceFileRef { Path = file.Path, Hash = file.Hash, Size = file.Size };
        }

        /// <summary>Every path of either snapshot with its status, by path.</summary>
        public static IReadOnlyList<WorkspaceFileChange> Compare(IReadOnlyList<WorkspaceFileRef> oldFiles, IReadOnlyList<WorkspaceFileRef> newFiles)
        {
            var before = ByPath(oldFiles);
            var after = ByPath(newFiles);
            return [.. before.Keys.Union(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(path =>
            {
                before.TryGetValue(path, out var old);
                after.TryGetValue(path, out var now);
                return new WorkspaceFileChange(path, old, now, StatusOf(old, now));
            })];
        }

        /// <summary>True when both snapshots hold the same paths with the same contents.</summary>
        public static bool Same(IReadOnlyList<WorkspaceFileRef> left, IReadOnlyList<WorkspaceFileRef> right)
            => Compare(left, right).All(c => c.Status == WorkspaceFileStatus.Unchanged);

        public static Dictionary<string, WorkspaceFileRef> ByPath(IEnumerable<WorkspaceFileRef> files)
        {
            var map = new Dictionary<string, WorkspaceFileRef>(StringComparer.Ordinal);
            foreach (var file in files) map[file.Path] = file;
            return map;
        }

        private static string StatusOf(WorkspaceFileRef? old, WorkspaceFileRef? now)
        {
            if (old is null) return WorkspaceFileStatus.Added;
            if (now is null) return WorkspaceFileStatus.Deleted;
            return old.Hash == now.Hash ? WorkspaceFileStatus.Unchanged : WorkspaceFileStatus.Modified;
        }
    }
}
