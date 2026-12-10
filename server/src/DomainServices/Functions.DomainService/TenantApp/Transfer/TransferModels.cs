namespace Functions.DomainService.TenantApp.Transfer
{
    // Export and import of a whole project's functions (zip). Names of config and secrets travel,
    // values never do.

    /// <summary>What an export reads: <c>draft</c>, <c>live</c> or a commit id.</summary>
    public static class TransferVersions
    {
        public const string Draft = "draft";
        public const string Live = "live";
    }

    /// <summary>The <c>blocks-export.json</c> manifest of an export zip (names only).</summary>
    public sealed record TransferManifest(
        int Format, string ProjectName, string Source, int? Version, string? CommitId, DateTime CreatedAt,
        IReadOnlyList<string> ConfigNames, IReadOnlyList<string> SecretNames);

    /// <summary>What the export dialog shows before the download: file name, file count and size (before compression).</summary>
    public sealed record ExportSummary(string FileName, string Source, string? CommitId, int? Version, int FileCount, long TotalBytes);

    /// <summary>The zip to download.</summary>
    public sealed record ExportFile(string FileName, byte[] Content);

    /// <summary>File status in an import review.</summary>
    public static class ImportFileStatus
    {
        public const string New = "new";
        public const string Changed = "changed";
        public const string OnlyHere = "onlyHere";
    }

    /// <summary>How a conflict is resolved: keep the draft's file, take the incoming one, or write both with conflict markers.</summary>
    public static class ImportResolution
    {
        public const string Mine = "mine";
        public const string Incoming = "incoming";
        public const string Both = "both";
    }

    /// <summary>Package change kinds: not here yet, newer in the import, older in the import (kept by default).</summary>
    public static class ImportPackageKind
    {
        public const string Add = "add";
        public const string Update = "update";
        public const string Older = "older";
    }

    /// <summary>Where the import comes from, as the review header shows it.</summary>
    public sealed record ImportSourceView(string Kind, string Label, string? ProjectName, string? Version, string? FileName, int FileCount);

    /// <summary>One file of the review. <c>Conflict</c>: changed in the draft (against its base) and by the import.</summary>
    public sealed record ImportFileEntry(string Path, string Status, bool Conflict, int Additions, int Deletions);

    /// <summary>One package of the review (from the <c>dependencies</c> of package.json).</summary>
    public sealed record ImportPackageEntry(string Name, string Kind, string? Here, string Incoming);

    /// <summary>
    /// A function whose settings the import adds or changes. <c>AccessBefore</c>/<c>AccessAfter</c>: <c>public</c>,
    /// <c>signed-in</c>, <c>permission:&lt;name&gt;</c> or <c>rules</c>. <c>NewPermission</c>: an IAM permission the import
    /// adds (created with no roles).
    /// </summary>
    public sealed record ImportSettingsEntry(
        string FunctionId, bool IsNew, IReadOnlyList<string> Changes, string? AccessBefore, string? AccessAfter, bool AccessLooser, string? NewPermission);

    /// <summary>A config or secret name the import's code reads, and whether it is missing in this project.</summary>
    public sealed record ImportNameEntry(string Name, string Kind, bool Missing);

    /// <summary>The review of an import, valid until <c>ExpiresAt</c> and only for the draft version it was made on.</summary>
    public sealed record ImportPreview(
        string PreviewId, DateTime ExpiresAt, ImportSourceView Source, string ProjectName, string? DraftBaseCommitId, long DraftVersion,
        IReadOnlyList<ImportFileEntry> Files, IReadOnlyList<ImportPackageEntry> Packages, IReadOnlyList<ImportSettingsEntry> Settings,
        IReadOnlyList<ImportNameEntry> Names);

    /// <summary>The two sides of one file for the diff (null = the file is absent on that side); <c>Base</c> is the draft's base.</summary>
    public sealed record ImportFileContent(string Path, string? Mine, string? Incoming, string? Base);

    /// <summary>The choice for one file: include it (default true) and, for a conflict, its resolution.</summary>
    public sealed record ImportFileChoice(string? Path, bool Include = true, string? Resolution = null);

    /// <summary>The choice for one package: take the incoming version or keep this project's.</summary>
    public sealed record ImportPackageChoice(string? Name, bool Take);

    /// <summary>What to apply; files and packages not listed take their defaults.</summary>
    public sealed record ImportApplyRequest(IReadOnlyList<ImportFileChoice>? Files, IReadOnlyList<ImportPackageChoice>? Packages, bool RemoveOnlyHere);

    /// <summary>What the import changed in the draft. <c>ToEdit</c>: files written with conflict markers ("Edit both").</summary>
    public sealed record ImportApplyResult(
        long Version, int Added, int Changed, int Removed, int ConflictsResolved, IReadOnlyList<string> ToEdit,
        IReadOnlyList<string> Packages, int Findings);
}
