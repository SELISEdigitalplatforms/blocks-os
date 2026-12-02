using MongoDB.Bson.Serialization.Attributes;

namespace Functions.DomainService.TenantApp.Scans
{
    // Early security checks of the editor (warn only). The deploy-time scan of the blocks-functions service stays the
    // hard gate; these answers never block a save or an add.

    /// <summary>State of a scan. <c>none</c> = no scan was asked for this version.</summary>
    public static class ScanStatus
    {
        public const string Pending = "pending";
        public const string Done = "done";
        public const string Unavailable = "unavailable";
        public const string Failed = "failed";
        public const string None = "none";
    }

    /// <summary>Limits of one scan call (same as the service's).</summary>
    public static class ScanLimits
    {
        public const int MaxFiles = 50;
        public const int MaxCodeBytes = 2 * 1024 * 1024;
        public const int MaxPackages = 50;
        public const int MaxVersionLength = 64;
        public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(20);
        public static readonly TimeSpan PackageCacheLife = TimeSpan.FromHours(6);
        public static readonly TimeSpan ResultRetention = TimeSpan.FromDays(30);
    }

    public sealed record CodeScanFile(string Path, string Content);

    /// <summary>One finding of the code scan. <c>Severity</c> is <c>error</c> or <c>warning</c>.</summary>
    public sealed class CodeScanFinding
    {
        public string RuleId { get; set; } = string.Empty;
        public string Severity { get; set; } = "warning";
        public string Path { get; set; } = string.Empty;
        public int Line { get; set; }
        public string Message { get; set; } = string.Empty;
        public string Fix { get; set; } = string.Empty;
    }

    /// <summary>What the code scan answered: <c>done</c> with findings, or <c>unavailable</c> / <c>failed</c> without.</summary>
    public sealed record CodeScanOutcome(string Status, IReadOnlyList<CodeScanFinding> Findings, long DurationMs);

    public sealed record PackageRef(string? Name, string? Version);

    public sealed record PackageScanRequest(IReadOnlyList<PackageRef>? Packages);

    /// <summary>The service's verdict on one package version. <c>Risk</c>: none, low, medium, high, critical.</summary>
    public sealed record PackageScanResult(
        string Name, string Version, string Risk, int IssueCount, string? FixedVersion, string? License, bool LicenseAllowed, bool Blocked, string? Reason);

    /// <summary>The answer of a package scan: <c>done</c>, or <c>unavailable</c> with the cached results only.</summary>
    public sealed record PackageScanAnswer(string Status, IReadOnlyList<PackageScanResult> Results);

    /// <summary>The code scan of one saved version (<c>GET scans/commits/{id}</c>).</summary>
    public sealed record CodeScanView(string CommitId, string Status, IReadOnlyList<CodeScanFinding> Findings, long DurationMs);

    /// <summary>The code scan result of one commit (tenant database, TTL 30 days on CreatedAt).</summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionAppScanResultEntity
    {
        /// <summary>The commit id (one result per commit).</summary>
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string CommitId { get; set; } = string.Empty;
        public string Status { get; set; } = ScanStatus.Pending;
        public List<CodeScanFinding> Findings { get; set; } = [];
        public DateTime CreatedAt { get; set; }
        public long DurationMs { get; set; }
    }

    /// <summary>One queued code scan: the commit and the user who saved it (the service's audit actor).</summary>
    public sealed record CodeScanJob(string TenantId, string CommitId, string? UserId);
}
