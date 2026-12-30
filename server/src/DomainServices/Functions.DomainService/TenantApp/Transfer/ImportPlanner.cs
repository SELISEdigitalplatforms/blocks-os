using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>The files on each side of an import, by path: the draft (mine), its base, and the import (incoming).</summary>
    internal sealed record ImportSides(
        IReadOnlyDictionary<string, string> Mine, IReadOnlyDictionary<string, string> Base, IReadOnlyDictionary<string, string> Incoming);

    /// <summary>One path of the review, with the contents of each side (null = absent there).</summary>
    internal sealed record PlannedFile(string Path, string Status, bool Conflict, int Additions, int Deletions, string? Mine, string? Incoming, string? Base);

    /// <summary>What an import would change: files (package.json is shown as packages), packages and function settings.</summary>
    internal sealed record ImportPlan(IReadOnlyList<PlannedFile> Files, IReadOnlyList<ImportPackageEntry> Packages, IReadOnlyList<ImportSettingsEntry> Settings);

    /// <summary>
    /// Compares an import with the draft. Same content = no change (not listed). A conflict is a file the draft changed
    /// against its base and the import changes too. package.json is never a file entry: its dependencies are the packages.
    /// </summary>
    internal static class ImportPlanner
    {
        public static ImportPlan Plan(ImportSides sides)
        {
            ArgumentNullException.ThrowIfNull(sides);
            var paths = sides.Mine.Keys.Union(sides.Incoming.Keys, StringComparer.Ordinal)
                .Where(p => p != WorkspacePathRules.PackageJson)
                .Order(StringComparer.Ordinal);
            var files = new List<PlannedFile>();
            foreach (var path in paths)
            {
                var file = PlanOne(path, sides);
                if (file is not null) files.Add(file);
            }
            var packages = ImportPackages.Compare(sides.Mine.GetValueOrDefault(WorkspacePathRules.PackageJson), sides.Incoming.GetValueOrDefault(WorkspacePathRules.PackageJson));
            var settings = ImportSettingsDiff.Compare(sides.Mine, sides.Incoming);
            return new ImportPlan(files, packages, settings);
        }

        private static PlannedFile? PlanOne(string path, ImportSides sides)
        {
            var mine = sides.Mine.GetValueOrDefault(path);
            var incoming = sides.Incoming.GetValueOrDefault(path);
            var baseText = sides.Base.GetValueOrDefault(path);
            if (incoming is null) return new PlannedFile(path, ImportFileStatus.OnlyHere, false, 0, 0, mine, null, baseText);
            if (string.Equals(mine, incoming, StringComparison.Ordinal)) return null;

            var mineChanged = !string.Equals(mine, baseText, StringComparison.Ordinal);
            var (additions, deletions) = Count(mine, incoming);
            var status = mine is null ? ImportFileStatus.New : ImportFileStatus.Changed;
            return new PlannedFile(path, status, mineChanged, additions, deletions, mine, incoming, baseText);
        }

        /// <summary>Lines added and removed from <paramref name="mine"/> to <paramref name="incoming"/>.</summary>
        internal static (int Additions, int Deletions) Count(string? mine, string incoming)
        {
            var before = LinesOf(mine);
            var after = LinesOf(incoming);
            var same = LineDiff.Matches(before, after).Count;
            return (after.Length - same, before.Length - same);
        }

        /// <summary>The lines of a text; an empty text has none and a final newline does not start a line.</summary>
        private static string[] LinesOf(string? text)
        {
            if (string.IsNullOrEmpty(text)) return [];
            var lines = LineDiff.Lines(text);
            return text.EndsWith('\n') ? lines[..^1] : lines;
        }
    }
}
