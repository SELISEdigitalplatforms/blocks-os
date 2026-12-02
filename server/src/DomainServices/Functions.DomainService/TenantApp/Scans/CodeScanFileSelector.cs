using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Scans
{
    /// <summary>Which files of a saved version the code scan reads: the <c>.ts</c> files added or changed since its parent.</summary>
    public static class CodeScanFileSelector
    {
        /// <summary>
        /// Added or changed <c>.ts</c> source files (not settings, not deleted ones), by path, at most 50 and 2 MiB in
        /// all (sizes as stored on the file). No parent = every <c>.ts</c> file is new.
        /// </summary>
        public static IReadOnlyList<WorkspaceFileRef> Changed(IReadOnlyList<WorkspaceFileRef> files, IReadOnlyList<WorkspaceFileRef>? parentFiles)
        {
            var before = (parentFiles ?? []).ToDictionary(f => f.Path, f => f.Hash, StringComparer.Ordinal);
            var picked = new List<WorkspaceFileRef>();
            long bytes = 0;
            foreach (var file in files.Where(f => IsScanned(f.Path)).OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                if (before.TryGetValue(file.Path, out var hash) && hash == file.Hash) continue;
                if (picked.Count == ScanLimits.MaxFiles || bytes + file.Size > ScanLimits.MaxCodeBytes) break;
                picked.Add(file);
                bytes += file.Size;
            }
            return picked;
        }

        private static bool IsScanned(string path)
            => WorkspacePathRules.IsSource(path) && path.EndsWith(".ts", StringComparison.Ordinal) && !path.EndsWith(".d.ts", StringComparison.Ordinal);
    }
}
