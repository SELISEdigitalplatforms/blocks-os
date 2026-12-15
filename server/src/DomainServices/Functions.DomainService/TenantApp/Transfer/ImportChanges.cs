using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>A file written with conflict markers ("Edit both"): its three sides for the merge editor.</summary>
    internal sealed record ImportConflict(string Path, string? Base, string Mine, string Incoming);

    /// <summary>The draft changes an import makes, and what the done screen counts.</summary>
    internal sealed record ImportChangeSet(
        IReadOnlyDictionary<string, string> Puts, IReadOnlyList<string> Deletes, IReadOnlyList<ImportConflict> ToEdit,
        IReadOnlyList<string> Packages, int Added, int Changed, int Resolved);

    /// <summary>
    /// Turns the review choices into draft changes. Files not chosen take their defaults (new and changed: included;
    /// only here: kept, removed only with "Remove files not in the import"). Every conflict needs a resolution; "Edit
    /// both" writes a 3-way merge of base, draft and import with conflict markers where both changed the same lines.
    /// </summary>
    internal static class ImportChanges
    {
        public static ImportChangeSet Build(ImportPlan plan, ImportSides sides, ImportApplyRequest request)
        {
            ArgumentNullException.ThrowIfNull(plan);
            ArgumentNullException.ThrowIfNull(request);
            var choices = ChoicesOf(plan, request.Files);
            var puts = new Dictionary<string, string>(StringComparer.Ordinal);
            var deletes = new List<string>();
            var toEdit = new List<ImportConflict>();
            int added = 0, changed = 0, resolved = 0;
            foreach (var file in plan.Files)
            {
                choices.TryGetValue(file.Path, out var choice);
                if (file.Status == ImportFileStatus.OnlyHere)
                {
                    if (request.RemoveOnlyHere && choice?.Include != false) deletes.Add(file.Path);
                    continue;
                }
                var take = file.Conflict ? Resolve(file, choice, toEdit) : choice?.Include != false;
                if (file.Conflict) resolved++;
                if (!take) continue;
                if (!toEdit.Exists(c => c.Path == file.Path)) puts[file.Path] = file.Incoming!;
                if (file.Status == ImportFileStatus.New) added++;
                else changed++;
            }
            var packages = PackagesOf(plan, request.Packages);
            var packageJson = ImportPackages.Merge(sides.Mine.GetValueOrDefault(WorkspacePathRules.PackageJson), sides.Incoming.GetValueOrDefault(WorkspacePathRules.PackageJson), packages);
            if (packageJson is not null) puts[WorkspacePathRules.PackageJson] = packageJson;
            foreach (var conflict in toEdit) puts[conflict.Path] = ThreeWayMerge.Merge(conflict.Base, conflict.Mine, conflict.Incoming).Text;
            return new ImportChangeSet(puts, deletes, toEdit, packages, added, changed, resolved);
        }

        /// <summary>True when the incoming side is taken (as is or merged into <paramref name="toEdit"/>); 400 without a valid resolution.</summary>
        private static bool Resolve(PlannedFile file, ImportFileChoice? choice, List<ImportConflict> toEdit)
        {
            switch (choice?.Resolution)
            {
                case ImportResolution.Mine:
                    return false;
                case ImportResolution.Incoming:
                    return true;
                case ImportResolution.Both when file.Mine is not null:
                    toEdit.Add(new ImportConflict(file.Path, file.Base, file.Mine, file.Incoming!));
                    return true;
                case ImportResolution.Both:
                    throw FunctionAppException.BadRequest($"'{file.Path}' was deleted in your draft: keep yours or take the incoming file.");
                default:
                    throw FunctionAppException.BadRequest($"Resolve every conflict first: '{file.Path}' (keep mine, take incoming or edit both).");
            }
        }

        private static Dictionary<string, ImportFileChoice> ChoicesOf(ImportPlan plan, IReadOnlyList<ImportFileChoice>? files)
        {
            var known = plan.Files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
            var result = new Dictionary<string, ImportFileChoice>(StringComparer.Ordinal);
            foreach (var choice in files ?? [])
            {
                if (choice?.Path is not { } path || !known.Contains(path)) throw FunctionAppException.BadRequest($"'{choice?.Path}' is not a file of this import.");
                if (!result.TryAdd(path, choice)) throw FunctionAppException.BadRequest($"'{path}' is chosen twice.");
                if (choice.Resolution is not (null or ImportResolution.Mine or ImportResolution.Incoming or ImportResolution.Both))
                    throw FunctionAppException.BadRequest("resolution is mine, incoming or both.");
            }
            return result;
        }

        /// <summary>The packages to take: new and newer ones unless turned off, older ones only when picked.</summary>
        private static List<string> PackagesOf(ImportPlan plan, IReadOnlyList<ImportPackageChoice>? choices)
        {
            var picked = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var choice in choices ?? [])
            {
                if (choice?.Name is not { } name || !plan.Packages.Any(p => p.Name == name)) throw FunctionAppException.BadRequest($"'{choice?.Name}' is not a package of this import.");
                picked[name] = choice.Take;
            }
            return [.. plan.Packages.Where(p => picked.TryGetValue(p.Name, out var take) ? take : p.Kind != ImportPackageKind.Older).Select(p => p.Name)];
        }
    }
}
