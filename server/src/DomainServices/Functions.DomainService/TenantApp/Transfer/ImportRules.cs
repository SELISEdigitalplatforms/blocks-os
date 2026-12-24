using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>
    /// What incoming files must pass before a review is made: the workspace rules of a save (path, file size, settings
    /// shape, unique ids, workspace size) and no paths that differ only in letter case, inside the import or against the draft.
    /// </summary>
    internal static class ImportRules
    {
        public static void RequireIncoming(IReadOnlyDictionary<string, string> files)
        {
            ArgumentNullException.ThrowIfNull(files);
            if (files.Count == 0) throw FunctionAppException.BadRequest("The import has no files.");
            if (files.Count > WorkspacePathRules.MaxFiles) throw FunctionAppException.BadRequest($"A workspace holds at most {WorkspacePathRules.MaxFiles} files.");
            if (files.Values.Sum(c => (long)WorkspacePathRules.SizeOf(c)) > WorkspacePathRules.MaxTotalBytes)
                throw new FunctionAppException(413, FunctionAppCodes.TooLarge, "The import is larger than a workspace can hold (20 MiB).");
            foreach (var (path, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                var problem = WorkspaceBatchService.OpProblem(new WorkspaceChangeOp(WorkspaceBatchService.PutOp, path, content));
                if (problem is not null) throw FunctionAppException.BadRequest($"{path}: {problem}");
            }
            var duplicate = WorkspacePathRules.DuplicateId(files.Keys);
            if (duplicate is not null) throw FunctionAppException.BadRequest(duplicate);
            var packages = ImportPackages.Problem(files.GetValueOrDefault(WorkspacePathRules.PackageJson));
            if (packages is not null) throw FunctionAppException.BadRequest(packages);
            RequireNoCaseClash(files.Keys, []);
        }

        /// <summary>400 naming the first two paths that differ only in letter case (within the import, or import against draft).</summary>
        public static void RequireNoCaseClash(IEnumerable<string> incoming, IEnumerable<string> mine)
        {
            var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in mine) seen.TryAdd(path, path);
            var inImport = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in incoming.Order(StringComparer.Ordinal))
            {
                if (!inImport.Add(path)) throw Clash(path, path);
                if (seen.TryGetValue(path, out var other) && other != path) throw Clash(other, path);
            }
        }

        private static FunctionAppException Clash(string a, string b)
            => FunctionAppException.BadRequest(a == b
                ? $"Two files of the import differ only in letter case ('{b}'). Rename one of them."
                : $"'{b}' in the import and '{a}' in your draft differ only in letter case. Rename one of them first.");
    }
}
