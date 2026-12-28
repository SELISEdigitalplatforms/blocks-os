using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.Genesis;
using Microsoft.AspNetCore.Http;

namespace Blocks.DataTransfer.Jobs;

public sealed record StartExportJob(string Area, JsonObject Parameters, long? RequestedCount);

/// <summary>An import of a stored file the preview read (<paramref name="ContentHash"/>), with the user's choices.</summary>
public sealed record StartImportJob(string Area, string Format, string FileId, string ContentHash, IReadOnlyList<ImportRowChoice> Rows);

/// <summary>The return value of a start; each feature endpoint answers with its own shape.</summary>
public sealed record DataTransferJobStarted(string JobId, string Status);

/// <summary>
/// Starts export and import jobs (Api; called by the feature endpoints after their own validation). Each call is a new
/// row and job: no concurrency or duplicate check (D26, D18).
/// </summary>
public interface IDataTransferJobService
{
    Task<DataTransferJobStarted> StartExportAsync(StartExportJob request, CancellationToken ct);

    Task<DataTransferJobStarted> StartImportAsync(StartImportJob request, CancellationToken ct);

    /// <summary>Queues step <c>Index</c> of a migration on its own queue, in the current (target) context.</summary>
    Task<DataTransferJobStarted> StartMigrationStepAsync(Migration.TransferMigrationPlan plan, CancellationToken ct);
}

public sealed class DataTransferJobService(IDataTransferJobStore store, IMessageClient messageClient, TransferAreaRegistry areas, TimeProvider time)
    : IDataTransferJobService
{
    public Task<DataTransferJobStarted> StartExportAsync(StartExportJob request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var area = Area(request.Area);
        var job = NewJob(request.Area, TransferKinds.Export);
        job.ParametersJson = (request.Parameters ?? []).ToJsonString(DataTransferJson.Options);
        job.RequestedCount = request.RequestedCount;
        return StartAsync(job, area.JobQueue, ct);
    }

    public Task<DataTransferJobStarted> StartImportAsync(StartImportJob request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var area = Area(request.Area);
        var job = NewJob(request.Area, TransferKinds.Import);
        job.ImportFormat = request.Format;
        job.ImportFileId = request.FileId;
        job.ContentHash = request.ContentHash;
        job.ImportChoicesJson = JsonSerializer.Serialize(request.Rows ?? [], DataTransferJson.Options);
        return StartAsync(job, area.JobQueue, ct);
    }

    public Task<DataTransferJobStarted> StartMigrationStepAsync(Migration.TransferMigrationPlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var step = plan.Steps[plan.Index];
        // The queue comes from the plan: the next step's area may be served by another worker part.
        var job = NewJob(step.Area, TransferKinds.Migrate);
        job.ParametersJson = JsonSerializer.Serialize(plan, DataTransferJson.Options);
        return StartAsync(job, step.Queue, ct);
    }

    private DataTransferJob NewJob(string area, string kind)
    {
        var context = BlocksContext.GetContext();
        if (context is not { IsAuthenticated: true } || string.IsNullOrEmpty(context.UserId) || string.IsNullOrEmpty(context.TenantId))
        {
            throw new DataTransferException(DataTransferCodes.UserRequired, StatusCodes.Status403Forbidden);
        }


        var now = time.GetUtcNow().UtcDateTime;
        return new DataTransferJob
        {
            JobId = Guid.NewGuid().ToString(),
            TenantId = context.TenantId,
            UserId = context.UserId,
            OriginalTenantId = string.IsNullOrEmpty(context.OriginalTenantId) ? context.TenantId : context.OriginalTenantId,
            OrganizationId = string.IsNullOrEmpty(context.OrganizationId) ? null : context.OrganizationId,
            Area = area,
            Kind = kind,
            Status = TransferStatuses.Queued,
            CreatedAt = now,
        };
    }

    private TransferArea Area(string name) =>
        areas.Find(name) ?? throw new ArgumentException($"Unknown transfer area '{name}'.", nameof(name));

    private async Task<DataTransferJobStarted> StartAsync(DataTransferJob job, string queue, CancellationToken ct)
    {
        await store.InsertAsync(job, ct).ConfigureAwait(false);
        try
        {
            // While the request context is current: Genesis writes it to the message header for the Worker.
            await messageClient.SendToConsumerAsync(new ConsumerMessage<DataTransferJobMessage>
            {
                ConsumerName = queue,
                Payload = new DataTransferJobMessage { JobId = job.JobId },
            }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            job.Status = TransferStatuses.Failed;
            job.ReasonCode = DataTransferCodes.QueueFailed;
            job.FinishedAt = time.GetUtcNow().UtcDateTime;
            await store.SaveAsync(job, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        return new DataTransferJobStarted(job.JobId, TransferStatuses.Queued);
    }
}
