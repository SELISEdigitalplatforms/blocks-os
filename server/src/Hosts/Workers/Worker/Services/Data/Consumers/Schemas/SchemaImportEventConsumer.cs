using Blocks.Notifications;
using Blocks.Genesis;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Notifications;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using DataGateway.DomainService.Models.Import;

namespace Data.Worker.Consumers.Schemas;

public class SchemaImportEventConsumer : IConsumer<SchemaImportEvent>
{
    private readonly ISchemaImportService _schemaImportService;
    private readonly ISchemaImportFileReader _fileReader;
    private readonly IBuiltInNotificationSender _notificationSender;
    private readonly ILogger<SchemaImportEventConsumer> _logger;

    public SchemaImportEventConsumer(
        ISchemaImportService schemaImportService,
        ISchemaImportFileReader fileReader,
        IBuiltInNotificationSender notificationSender,
        ILogger<SchemaImportEventConsumer> logger)
    {
        _schemaImportService = schemaImportService;
        _fileReader = fileReader;
        _notificationSender = notificationSender;
        _logger = logger;
    }

    public async Task Consume(SchemaImportEvent @event)
    {
        _logger.LogInformation("Consuming schema import event for fileId: {FileId}, projectKey: {ProjectKey}, items: {Items}",
            @event.FileId, @event.ProjectKey, @event.Items?.Count);

        var isSuccess = false;
        var result = new SchemaImportResult();
        // Only validation messages reach the user; any other failure sends none, never exception text.
        IReadOnlyList<string> errors = [];

        try
        {
            // The same reader as the review: the caller's project storage, at most 5 MB.
            var jsonBytes = await _fileReader.ReadAsync(@event.FileId);
            result = await _schemaImportService.ImportAsync(@event, jsonBytes);
            isSuccess = true;
        }
        catch (SchemaImportValidationException ex)
        {
            _logger.LogWarning(ex, "Schema import rejected by validation for fileId={FileId}, projectKey={ProjectKey}: {ErrorCount} errors", @event.FileId, @event.ProjectKey, ex.Errors.Count);
            errors = ex.Errors;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Schema import failed for fileId={FileId}, projectKey={ProjectKey}", @event.FileId, @event.ProjectKey);
            isSuccess = false;
        }
        finally
        {
            await SendNotificationAsync(isSuccess, @event, result, errors);
        }

        _logger.LogInformation("Schema import event consumed for fileId: {FileId}, success: {IsSuccess}", @event.FileId, isSuccess);
    }

    private Task SendNotificationAsync(bool isSuccess, SchemaImportEvent importEvent, SchemaImportResult result, IReadOnlyList<string> errors) =>
        _notificationSender.SendAsync(new BuiltInPayloadNotification(
            importEvent.CallerTenantId ?? string.Empty,
            "schema-import",
            new List<string> { importEvent.CallerUserId ?? string.Empty },
            new
            {
                IsSuccess = isSuccess,
                importEvent.FileId,
                ImportedSchemaCount = result.ImportedSchemaCount,
                Errors = errors.ToArray(),
                CorrelationId = importEvent.MessageCoRelationId,
                title = "Schema Import Completed",
                description = isSuccess
                    ? $"Schema import completed successfully."
                    : $"Schema import failed",
                Created = result.Created.ToArray(),
                Updated = result.Updated.ToArray(),
                Unchanged = result.Unchanged.ToArray(),
                Skipped = result.Skipped.ToArray(),
                FailedIndexes = result.FailedIndexes.ToArray(),
            },
            ResponseKey: importEvent.MessageCoRelationId,
            ResponseValue: isSuccess.ToString(),
            OrganizationId: importEvent.CallerOrganizationId));
}
