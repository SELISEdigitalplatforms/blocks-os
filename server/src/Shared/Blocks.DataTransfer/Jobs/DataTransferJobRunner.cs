using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.Genesis;
using Blocks.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;

namespace Blocks.DataTransfer.Jobs;

/// <summary>
/// Runs one job in the Worker, in the <see cref="BlocksContext"/> Genesis restored from the message header (never
/// built or replaced here). Scoped: one instance per message. No claim, status check, retry or rollback (D29): a second
/// delivery runs the job again.
/// </summary>
public sealed partial class DataTransferJobRunner(
    IDataTransferJobStore store,
    ITransferFileStore fileStore,
    IBuiltInNotificationSender notifications,
    TransferHandlerRegistry handlers,
    TransferAreaRegistry areas,
    IDataTransferHelper helper,
    IServiceProvider scope,
    TimeProvider time,
    ILogger<DataTransferJobRunner> logger)
{
    [SuppressMessage("Design", "CA1031", Justification = "Any handler failure ends the job as Failed/INTERNAL_ERROR (spec 6.5).")]
    public async Task RunAsync(string jobId, CancellationToken ct)
    {
        var userId = BlocksContext.GetContext()?.UserId ?? string.Empty;
        var job = await store.GetAsync(jobId, userId, ct).ConfigureAwait(false);
        if (job is null)
        {
            LogMissing(logger, jobId);
            return;
        }

        job.Status = TransferStatuses.Running;
        job.StartedAt = Now();
        await store.SaveAsync(job, ct).ConfigureAwait(false);

        try
        {
            if (job.Kind == TransferKinds.Migrate)
            {
                await scope.GetRequiredService<Migration.TransferMigrationJobRunner>().RunAsync(job, ct).ConfigureAwait(false);
                return;
            }

            var handler = handlers.Resolve(scope, job.Area, job.Kind);
            switch (handler)
            {
                case ITransferExportHandler export:
                    await ExportAsync(job, export, ct).ConfigureAwait(false);
                    break;
                case ITransferImportHandler import:
                    await ImportAsync(job, import, ct).ConfigureAwait(false);
                    break;
                default:
                    Fail(job, DataTransferCodes.HandlerMissing);
                    break;
            }
        }
        catch (DataTransferException ex)
        {
            LogHandlerCode(logger, job.JobId, ex.Code);
            Fail(job, ex.Code);
        }
        catch (Exception ex)
        {
            LogHandlerError(logger, job.JobId, ex.GetType().Name);
            Fail(job, DataTransferCodes.InternalError);
        }
        finally
        {
            await FinishAsync(job).ConfigureAwait(false);
        }
    }

    private async Task ExportAsync(DataTransferJob job, ITransferExportHandler handler, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), "data-transfer-" + Guid.NewGuid().ToString("N"));
        try
        {
            TransferExportOutcome outcome;
            var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);
            await using (output.ConfigureAwait(false))
            {
                var parameters = JsonNode.Parse(job.ParametersJson ?? "{}") as JsonObject ?? [];
                outcome = await handler.RunAsync(new TransferExportContext(job.JobId, job.Area, parameters, job.RequestedCount, output), ct)
                    .ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
            }

            var size = new FileInfo(path).Length;
            string? fileId;
            var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
            await using (input.ConfigureAwait(false))
            {
                fileId = await fileStore.SaveAsync(input, size, outcome.FileName, areas.Find(job.Area)?.StorageFolder, ct).ConfigureAwait(false);
            }

            if (fileId is null)
            {
                Fail(job, DataTransferCodes.StorageFailed);
                return;
            }

            job.Status = TransferStatuses.Ready;
            job.ReasonCode = null;
            job.FileId = fileId;
            job.FileName = outcome.FileName;
            job.ContentType = outcome.ContentType;
            job.SizeInBytes = size;
            job.ItemCount = outcome.ItemCount;
            job.FinishedAt = Now();
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException ex)
            {
                LogTempNotDeleted(logger, job.JobId, ex.GetType().Name);
            }
        }
    }

    private async Task ImportAsync(DataTransferJob job, ITransferImportHandler handler, CancellationToken ct)
    {
        if (areas.Find(job.Area) is not { } area)
        {
            Fail(job, DataTransferCodes.HandlerMissing);
            return;
        }

        // The file the user reviewed, read again as the requester: a replaced file is refused.
        var bytes = await fileStore.ReadAsync(job.ImportFileId ?? string.Empty, null, area.MaxImportFileBytes, ct).ConfigureAwait(false);
        if (!string.Equals(TransferContentHash.Of(bytes), job.ContentHash, StringComparison.Ordinal))
        {
            Fail(job, DataTransferCodes.FileChanged);
            return;
        }

        var envelope = helper.Unwrap(bytes, area.ReadOptions);
        area.Prepare(envelope, helper);
        var rows = JsonSerializer.Deserialize<List<ImportRowChoice>>(job.ImportChoicesJson ?? "[]", DataTransferJson.Options) ?? [];
        var result = await handler.ApplyAsync(
            new TransferImportContext(job.JobId, job.Area, job.ImportFormat ?? string.Empty, envelope.Items, envelope.MaskedValues,
                envelope.SchemaVersion, rows, helper.IsSamePlace(envelope.Source)),
            ct).ConfigureAwait(false);

        job.Status = TransferStatuses.Done;
        job.ReasonCode = null;
        job.ImportResultJson = JsonSerializer.Serialize(result, DataTransferJson.Options);
        job.FinishedAt = Now();
    }

    private void Fail(DataTransferJob job, string code)
    {
        job.Status = TransferStatuses.Failed;
        job.ReasonCode = code;
        job.FileId = null;
        job.FinishedAt = Now();
    }

    /// <summary>Saves the end status, then notifies and audits, each best effort.</summary>
    [SuppressMessage("Design", "CA1031", Justification = "The notification and the audit row are best effort; a failure is logged.")]
    private async Task FinishAsync(DataTransferJob job)
    {
        if (job.Status is not (TransferStatuses.Ready or TransferStatuses.Done or TransferStatuses.Failed))
        {
            // The handler was cancelled before an end status: nothing to report (D29).
            return;
        }

        if (job.Kind == TransferKinds.Import && areas.Find(job.Area)?.SecretFields.Count > 0)
        {
            // Typed-in secrets live only as long as the job (D9).
            job.ImportChoicesJson = null;
        }

        await store.SaveAsync(job, CancellationToken.None).ConfigureAwait(false);

        // A migration step is reported on the migration, not as an import of its own.
        if (job.Kind == TransferKinds.Migrate) return;

        try
        {
            var name = job.Kind == TransferKinds.Export ? TransferNotificationNames.ExportFinished : TransferNotificationNames.ImportFinished;
            var sent = await notifications.SendAsync(new BuiltInPayloadNotification(
                job.OriginalTenantId, name, [job.UserId], NotificationPayload(job), OrganizationId: job.OrganizationId)).ConfigureAwait(false);
            if (!sent) LogNotifyFailed(logger, job.JobId, "not queued");
        }
        catch (Exception ex)
        {
            LogNotifyFailed(logger, job.JobId, ex.GetType().Name);
        }

        try
        {
            await store.InsertAuditAsync(Audit(job), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogAuditFailed(logger, job.JobId, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Ids, plus the fixed <c>title</c>, <c>description</c> and <c>isSuccess</c> the notification list shows (as every
    /// other built-in notification has); no URL, file name, item name or error message. <c>fileId</c> lets the client
    /// download a Ready export.
    /// </summary>
    internal static Dictionary<string, object?> NotificationPayload(DataTransferJob job)
    {
        var failed = job.Status == TransferStatuses.Failed;
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["jobId"] = job.JobId,
            ["projectKey"] = job.TenantId,
            ["area"] = job.Area,
            ["kind"] = job.Kind,
            ["status"] = job.Status,
            ["reasonCode"] = job.ReasonCode,
            ["fileId"] = job.FileId,
            ["title"] = TransferNotificationText.Title(job.Kind, failed),
            ["description"] = TransferNotificationText.Description(job, failed),
            ["isSuccess"] = !failed,
        };
    }

    private BsonDocument Audit(DataTransferJob job)
    {
        var result = job.ImportResultJson is null ? null : JsonSerializer.Deserialize<ImportResult>(job.ImportResultJson, DataTransferJson.Options);
        return new BsonDocument
        {
            ["_id"] = Guid.NewGuid().ToString(),
            ["TenantId"] = job.TenantId,
            ["UserId"] = job.UserId,
            ["OrganizationId"] = (BsonValue?)job.OrganizationId ?? BsonNull.Value,
            ["JobId"] = job.JobId,
            ["Area"] = job.Area,
            ["Kind"] = job.Kind,
            ["Status"] = job.Status,
            ["ReasonCode"] = (BsonValue?)job.ReasonCode ?? BsonNull.Value,
            ["ItemCount"] = job.ItemCount is { } count ? count : BsonNull.Value,
            ["Created"] = result is null ? BsonNull.Value : result.Created,
            ["Skipped"] = result is null ? BsonNull.Value : result.Skipped,
            ["Failed"] = result is null ? BsonNull.Value : result.Failed,
            ["FileId"] = (BsonValue?)job.FileId ?? BsonNull.Value,
            ["CreatedAt"] = Now(),
        };
    }

    private DateTime Now() => time.GetUtcNow().UtcDateTime;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data transfer job {JobId} not found for the requester; nothing to run.")]
    private static partial void LogMissing(ILogger logger, string jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data transfer job {JobId} failed with {Code}.")]
    private static partial void LogHandlerCode(ILogger logger, string jobId, string code);

    [LoggerMessage(Level = LogLevel.Error, Message = "Data transfer job {JobId} failed ({ExceptionType}).")]
    private static partial void LogHandlerError(ILogger logger, string jobId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data transfer job {JobId}: the temp file could not be deleted ({ExceptionType}).")]
    private static partial void LogTempNotDeleted(ILogger logger, string jobId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data transfer job {JobId}: the notification was not sent ({Failure}).")]
    private static partial void LogNotifyFailed(ILogger logger, string jobId, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data transfer job {JobId}: the audit row was not written ({ExceptionType}).")]
    private static partial void LogAuditFailed(ILogger logger, string jobId, string exceptionType);
}
