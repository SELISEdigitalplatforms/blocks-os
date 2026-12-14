using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Blocks.Genesis;

namespace Blocks.DataTransfer.Jobs;

public sealed record StartExportJob(string Area, JsonObject Parameters, long? RequestedCount);

public sealed record StartImportJob(string Area, string Format, IReadOnlyList<JsonObject> Items,
    IReadOnlyList<MaskedValue> MaskedValues, int SourceVersion, IReadOnlyList<ImportRowChoice> Rows);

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
}

public sealed class DataTransferJobService(IDataTransferJobStore store, IMessageClient messageClient, TimeProvider time)
    : IDataTransferJobService
{
    internal static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    public Task<DataTransferJobStarted> StartExportAsync(StartExportJob request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var job = NewJob(request.Area, TransferKinds.Export);
        job.ParametersJson = (request.Parameters ?? []).ToJsonString(DataTransferJson.Options);
        job.RequestedCount = request.RequestedCount;
        return StartAsync(job, ct);
    }

    public Task<DataTransferJobStarted> StartImportAsync(StartImportJob request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var job = NewJob(request.Area, TransferKinds.Import);
        job.ImportFormat = request.Format;
        job.ImportItemsJson = JsonSerializer.Serialize(
            new StoredImportItems
            {
                Items = request.Items ?? [],
                MaskedValues = request.MaskedValues ?? [],
                SourceVersion = request.SourceVersion,
            },
            DataTransferJson.Options);
        job.ImportChoicesJson = JsonSerializer.Serialize(request.Rows ?? [], DataTransferJson.Options);
        return StartAsync(job, ct);
    }

    private DataTransferJob NewJob(string area, string kind)
    {
        var context = BlocksContext.GetContext();
        if (context is not { IsAuthenticated: true } || string.IsNullOrEmpty(context.UserId) || string.IsNullOrEmpty(context.TenantId))
        {
            throw new InvalidOperationException("A transfer job needs a signed-in user.");
        }

        if (!TransferAreas.IsValid(area)) throw new ArgumentException($"Unknown transfer area '{area}'.", nameof(area));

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
            ExpiresAt = now + Retention,
        };
    }

    private async Task<DataTransferJobStarted> StartAsync(DataTransferJob job, CancellationToken ct)
    {
        await store.InsertAsync(job, ct).ConfigureAwait(false);
        try
        {
            // While the request context is current: Genesis writes it to the message header for the Worker.
            await messageClient.SendToConsumerAsync(new ConsumerMessage<DataTransferJobMessage>
            {
                ConsumerName = DataTransferQueues.Jobs,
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

/// <summary>The stored import input (<see cref="DataTransferJob.ImportItemsJson"/>).</summary>
internal sealed class StoredImportItems
{
    public IReadOnlyList<JsonObject> Items { get; set; } = [];

    public IReadOnlyList<MaskedValue> MaskedValues { get; set; } = [];

    public int SourceVersion { get; set; }
}
