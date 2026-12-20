using System.Globalization;
using System.Text.Json;
using Blocks.DataTransfer.Contracts;

namespace Blocks.DataTransfer.Jobs;

/// <summary>
/// The fixed English title and description of an <c>export-finished</c> / <c>import-finished</c> notification, as the
/// notification list shows them. The console's toast has its own translated text; these match it.
/// </summary>
internal static class TransferNotificationText
{
    /// <summary>The area names as the console shows them (<c>os.data-transfer</c> <c>AREA.*</c>).</summary>
    private static readonly Dictionary<string, string> _areaNames = new(StringComparer.Ordinal)
    {
        ["workflow"] = "Workflow",
        ["scheduler"] = "Scheduler",
        ["localization"] = "Languages and modules",
        ["glossary"] = "Glossary",
        ["mail-template"] = "Mail templates",
        ["notification-config"] = "Notification configurations",
        ["actions"] = "Actions",
        ["webhooks"] = "Webhooks",
        ["push-settings"] = "Push settings",
        ["api-endpoint-settings"] = "API endpoint settings",
        ["storage-config"] = "Storage configurations",
        ["platform-data-access"] = "Platform data access",
        ["iam"] = "Roles and permissions",
        ["integrations"] = "Integrations",
    };

    public static string AreaName(string area) => _areaNames.TryGetValue(area, out var name) ? name : area;

    public static string Title(string kind, bool failed) => (kind == TransferKinds.Export, failed) switch
    {
        (true, false) => "Your export is ready",
        (true, true) => "Your export failed",
        (false, false) => "Your import finished",
        (false, true) => "Your import failed",
    };

    public static string Description(DataTransferJob job, bool failed)
    {
        var area = AreaName(job.Area);
        var isExport = job.Kind == TransferKinds.Export;
        if (failed)
        {
            var reason = string.IsNullOrEmpty(job.ReasonCode) ? string.Empty : $" ({job.ReasonCode})";
            return isExport
                ? $"{area}: the export file could not be made{reason}."
                : $"{area}: the import could not finish{reason}.";
        }

        if (isExport) return $"{area}: the export file is ready to download.";

        var result = ReadResult(job.ImportResultJson);
        return result is null
            ? $"{area}: the import finished."
            : string.Format(CultureInfo.InvariantCulture, "{0}: {1} created, {2} updated, {3} skipped, {4} failed.",
                area, result.Created, result.Updated, result.Skipped, result.Failed);
    }

    private static ImportResult? ReadResult(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<ImportResult>(json, DataTransferJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
