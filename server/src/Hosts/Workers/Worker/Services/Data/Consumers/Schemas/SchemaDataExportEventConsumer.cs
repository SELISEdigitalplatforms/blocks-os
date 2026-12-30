using Blocks.Genesis;
using Blocks.Notifications;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Services;

namespace Data.Worker.Consumers.Schemas;

/// <summary>
/// Runs one schema data export (spec #345): builds the file from the project's records, uploads it to the project's
/// storage, writes the audit record, and always sends exactly one <c>schema-export</c> notification with
/// <c>Kind "schema-data-export"</c> (§6.4). Runs behind the <c>SchemaDataExport</c> heavy-job gate. Logs carry only the
/// file id, project, schema name, record count and failure type.
/// </summary>
public sealed partial class SchemaDataExportEventConsumer(
    ISchemaDataExportService exports,
    SchemaDataExportUploader uploader,
    IBuiltInNotificationSender notifications,
    ILogger<SchemaDataExportEventConsumer> logger) : IConsumer<SchemaDataExportEvent>
{
    public const string NotificationName = "schema-export";
    public const string Kind = "schema-data-export";

    public async Task Consume(SchemaDataExportEvent context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var isSuccess = false;
        try
        {
            // Storage writes to the project of the message's security context: it must be the event's project (C5).
            if (!string.Equals(BlocksContext.GetContext()?.TenantId, context.ProjectKey, StringComparison.Ordinal))
                throw new SchemaDataExportException("The message's project is not the event's project.");

            using var file = await exports.BuildExportFileAsync(context);
            isSuccess = await uploader.UploadAsync(context.FileId, file);
            if (isSuccess)
            {
                await exports.InsertExportRecordAsync(context, file);
                LogDone(logger, context.FileId, context.ProjectKey, context.SchemaName, file.RecordCount);
            }
        }
        catch (Exception ex)
        {
            // The type only: a message could carry a value of the data.
            LogFailed(logger, context.FileId, context.ProjectKey, context.SchemaName, ex.GetType().Name);
            isSuccess = false;
        }
        finally
        {
            await SendNotificationAsync(isSuccess, context);
        }
    }

    private Task SendNotificationAsync(bool isSuccess, SchemaDataExportEvent exportEvent) =>
        notifications.SendAsync(new BuiltInPayloadNotification(
            exportEvent.CallerTenantId ?? string.Empty,
            NotificationName,
            [exportEvent.CallerUserId ?? string.Empty],
            new
            {
                IsSuccess = isSuccess,
                exportEvent.FileId,
                Kind,
                exportEvent.ProjectKey,
                exportEvent.SchemaName,
                title = "Data Export Completed",
                description = isSuccess ? "Data export completed successfully." : "Data export failed.",
            },
            ResponseKey: exportEvent.MessageCoRelationId,
            ResponseValue: isSuccess.ToString(),
            OrganizationId: exportEvent.CallerOrganizationId));

    [LoggerMessage(Level = LogLevel.Information, Message = "Schema data export stored: fileId={FileId}, projectKey={ProjectKey}, schemaName={SchemaName}, records={RecordCount}")]
    private static partial void LogDone(ILogger logger, string fileId, string projectKey, string schemaName, long recordCount);

    [LoggerMessage(Level = LogLevel.Error, Message = "Schema data export failed: fileId={FileId}, projectKey={ProjectKey}, schemaName={SchemaName}, failure={Failure}")]
    private static partial void LogFailed(ILogger logger, string fileId, string projectKey, string schemaName, string failure);
}
