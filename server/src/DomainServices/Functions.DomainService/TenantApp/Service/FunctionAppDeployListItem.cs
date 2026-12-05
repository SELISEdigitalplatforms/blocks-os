using System.Text.Json;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>
    /// A deploy of the list with its build result: <c>BuildStatus</c> (null until the build reported), error and
    /// warning counts, and the first errors of the builder report (<c>{ code, where, message, fix }</c>).
    /// </summary>
    public sealed record FunctionAppDeployListItem(
        string DeployId, string Kind, string? CommitId, string? BuildId, string? RequestedBy, DateTime RequestedAt,
        string Status, string Stage, string? ErrorCode, DateTime? FinishedAt,
        string? BuildStatus, int ErrorCount, int WarningCount, IReadOnlyList<WorkspaceCheckFinding> Findings,
        string? NodeVersion = null)
    {
        public const int MaxFindings = 5;

        public static FunctionAppDeployListItem Of(FunctionAppDeployEntity deploy, FunctionAppBuildEntity? build)
        {
            ArgumentNullException.ThrowIfNull(deploy);
            return new(deploy.DeployId, deploy.Kind, deploy.CommitId, deploy.BuildId, deploy.RequestedBy, deploy.RequestedAt,
                deploy.Status, deploy.Stage, deploy.ErrorCode, deploy.FinishedAt,
                build?.Status, build?.ErrorCount ?? 0, build?.WarningCount ?? 0, FirstErrors(build?.ReportJson), deploy.NodeVersion);
        }

        /// <summary>The first errors of a builder report; a missing or broken report gives none.</summary>
        internal static IReadOnlyList<WorkspaceCheckFinding> FirstErrors(string? reportJson)
        {
            if (string.IsNullOrEmpty(reportJson)) return [];
            try
            {
                using var report = JsonDocument.Parse(reportJson);
                if (!report.RootElement.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array) return [];
                return [.. errors.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Take(MaxFindings)
                    .Select(e => new WorkspaceCheckFinding(Text(e, "code"), Text(e, "where"), Text(e, "message"), Text(e, "fix")))];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        private static string Text(JsonElement item, string name)
            => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
    }
}
