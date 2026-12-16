using System.Collections.Concurrent;
using Blocks.Genesis;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Blocks.DataTransfer.Jobs;

/// <summary>The job and history rows of the context tenant. Reads for a user always filter on the owner.</summary>
public interface IDataTransferJobStore
{
    Task InsertAsync(DataTransferJob job, CancellationToken ct);

    /// <summary>A plain replace: no status check (D29).</summary>
    Task SaveAsync(DataTransferJob job, CancellationToken ct);

    /// <summary>The row when <paramref name="userId"/> owns it, else null.</summary>
    Task<DataTransferJob?> GetAsync(string jobId, string userId, CancellationToken ct);

    /// <summary>One audit row of a job that reached an end status.</summary>
    Task InsertAuditAsync(BsonDocument audit, CancellationToken ct);
}

public sealed class DataTransferJobStore(IDbContextProvider dbContextProvider) : IDataTransferJobStore
{
    public const string JobsCollection = "DataTransferJobs";
    public const string AuditCollection = "DataTransferAuditLogs";

    private static readonly ConcurrentDictionary<string, Lazy<Task>> _indexesEnsured = new(StringComparer.Ordinal);

    private static string TenantId => BlocksContext.GetContext()?.TenantId ?? string.Empty;

    private async Task<IMongoCollection<DataTransferJob>> JobsAsync(CancellationToken ct)
    {
        var database = dbContextProvider.GetDatabase(TenantId);
        var jobs = database.GetCollection<DataTransferJob>(JobsCollection);
        await EnsureIndexesAsync(database.DatabaseNamespace.DatabaseName, jobs, ct).ConfigureAwait(false);
        return jobs;
    }

    private static Task EnsureIndexesAsync(string key, IMongoCollection<DataTransferJob> jobs, CancellationToken ct)
    {
        var ensured = _indexesEnsured.GetOrAdd(key, _ => new Lazy<Task>(() => CreateIndexesAsync(jobs, ct)));
        if (ensured.Value.IsFaulted || ensured.Value.IsCanceled) _indexesEnsured.TryRemove(key, out _);
        return ensured.Value;
    }

    internal static Task CreateIndexesAsync(IMongoCollection<DataTransferJob> jobs, CancellationToken ct)
    {
        var keys = Builders<DataTransferJob>.IndexKeys;
        return jobs.Indexes.CreateManyAsync(
        [
            new CreateIndexModel<DataTransferJob>(
                keys.Ascending(j => j.Kind).Ascending(j => j.CreatedAt), new CreateIndexOptions { Name = "Kind_CreatedAt" }),
        ], ct);
    }

    public async Task InsertAsync(DataTransferJob job, CancellationToken ct) =>
        await (await JobsAsync(ct).ConfigureAwait(false)).InsertOneAsync(job, cancellationToken: ct).ConfigureAwait(false);

    public async Task SaveAsync(DataTransferJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var jobs = await JobsAsync(ct).ConfigureAwait(false);
        await jobs.ReplaceOneAsync(j => j.JobId == job.JobId && j.TenantId == job.TenantId, job, cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<DataTransferJob?> GetAsync(string jobId, string userId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(jobId) || string.IsNullOrEmpty(userId)) return null;
        var tenantId = TenantId;
        var jobs = await JobsAsync(ct).ConfigureAwait(false);
        return await jobs.Find(j => j.JobId == jobId && j.TenantId == tenantId && j.UserId == userId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    public Task InsertAuditAsync(BsonDocument audit, CancellationToken ct) =>
        dbContextProvider.GetDatabase(TenantId).GetCollection<BsonDocument>(AuditCollection)
            .InsertOneAsync(audit, cancellationToken: ct);
}
