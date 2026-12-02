namespace Localization.DomainService.Services
{
    /// <summary>The states of an export record (<c>UilmExportedFiles.Status</c>). A row without a status was written before it existed and is <see cref="Ready"/>.</summary>
    public static class UilmExportStatus
    {
        public const string InProgress = "InProgress";
        public const string Ready = "Ready";
        public const string Failed = "Failed";

        /// <summary>An export still <see cref="InProgress"/> this long after it was queued is reported as <see cref="Failed"/> with <c>EXPORT_TIMED_OUT</c>.</summary>
        public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(60);

        public static readonly IReadOnlyList<string> All = [InProgress, Ready, Failed];

        /// <summary>Matches <paramref name="value"/> to a status, ignoring case and surrounding spaces.</summary>
        public static bool TryNormalize(string? value, out string status)
        {
            var trimmed = value?.Trim();
            status = All.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
            return status.Length > 0;
        }
    }
}
