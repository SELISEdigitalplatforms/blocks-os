using Blocks.Genesis;
using Blocks.Notifications;
using DataGateway.DomainService.Models.Events;
using DataGateway.Rest.Import;

namespace Data.Worker.Consumers.DataImport;

/// <summary>
/// Runs one data import (spec #385 §6.3) behind the <c>DataImport</c> heavy-job gate and always sends exactly one
/// <c>data-import</c> notification to the caller, also when the job fails unexpectedly; the message is then
/// acknowledged, as for the schema import. A redelivered message runs the import again (D23).
/// </summary>
public sealed partial class DataImportEventConsumer(
    IDataImportJob job,
    IBuiltInNotificationSender notifications,
    ILogger<DataImportEventConsumer> logger) : IConsumer<DataImportEvent>
{
    public async Task Consume(DataImportEvent context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var outcome = DataImportOutcome.Failed(DataImportCodes.ImportFailed);
        try
        {
            outcome = await job.RunAsync(context);
        }
        catch (Exception ex)
        {
            // The type only: a message could carry a value of the file.
            LogFailed(logger, ex.GetType().Name, context.FileId, context.ProjectKey, context.SchemaName);
        }
        finally
        {
            await notifications.SendAsync(DataImportNotification.For(context, outcome));
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Data import job failed ({Failure}): fileId={FileId}, projectKey={ProjectKey}, schemaName={SchemaName}")]
    private static partial void LogFailed(ILogger logger, string failure, string fileId, string projectKey, string schemaName);
}
