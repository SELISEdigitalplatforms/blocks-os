using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using MongoDB.Bson;

namespace Shared.Tests.DataTransfer.Jobs;

/// <summary>An in-memory job store with the real store's owner and tenant filters (the Mongo store needs a database).</summary>
internal sealed class FakeJobStore : IDataTransferJobStore
{
    public ConcurrentDictionary<string, DataTransferJob> Rows { get; } = new();

    public List<BsonDocument> Audits { get; } = [];

    public List<string> Saves { get; } = [];

    public bool FailAudit { get; set; }

    public Task InsertAsync(DataTransferJob job, CancellationToken ct)
    {
        Rows[job.JobId] = Copy(job);
        return Task.CompletedTask;
    }

    public Task SaveAsync(DataTransferJob job, CancellationToken ct)
    {
        Saves.Add(job.Status);
        Rows[job.JobId] = Copy(job);
        return Task.CompletedTask;
    }

    public Task<DataTransferJob?> GetAsync(string jobId, string userId, CancellationToken ct)
    {
        var tenant = BlocksContext.GetContext()?.TenantId;
        return Task.FromResult(Rows.TryGetValue(jobId, out var row) && row.UserId == userId && row.TenantId == tenant ? Copy(row) : null);
    }

    public Task<IReadOnlyList<DataTransferJob>> GetExportsToExpireAsync(DateTime now, CancellationToken ct)
    {
        var tenant = BlocksContext.GetContext()?.TenantId;
        return Task.FromResult<IReadOnlyList<DataTransferJob>>(Rows.Values
            .Where(r => r.TenantId == tenant && r.Kind == TransferKinds.Export && r.ExpiresAt <= now
                && (r.Status != TransferStatuses.Expired || r.FileId != null))
            .Select(Copy).ToList());
    }

    public Task<long> DeleteImportsCreatedBeforeAsync(DateTime cutoff, CancellationToken ct)
    {
        var tenant = BlocksContext.GetContext()?.TenantId;
        var old = Rows.Values.Where(r => r.TenantId == tenant && r.Kind == TransferKinds.Import && r.CreatedAt <= cutoff).ToList();
        foreach (var row in old) Rows.TryRemove(row.JobId, out _);
        return Task.FromResult((long)old.Count);
    }

    public Task InsertAuditAsync(BsonDocument audit, CancellationToken ct)
    {
        if (FailAudit) throw new InvalidOperationException("audit down");
        Audits.Add(audit);
        return Task.CompletedTask;
    }

    private static DataTransferJob Copy(DataTransferJob job) => (DataTransferJob)typeof(DataTransferJob)
        .GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(job, null)!;
}

internal sealed class FakeExportHandler(string area) : ITransferExportHandler
{
    public string Area { get; } = area;

    public byte[] Content { get; set; } = "[1,2]"u8.ToArray();

    public Exception? Throw { get; set; }

    public TransferExportContext? Seen { get; private set; }

    public BlocksContext? SeenContext { get; private set; }

    public async Task<TransferExportOutcome> RunAsync(TransferExportContext context, CancellationToken ct)
    {
        Seen = context;
        SeenContext = BlocksContext.GetContext();
        if (Throw is not null) throw Throw;
        await context.Output.WriteAsync(Content, ct);
        return new TransferExportOutcome("schedules-20261203-100000.json", "application/json", 2);
    }
}

internal sealed class FakeImportHandler(string area) : ITransferImportHandler
{
    public string Area { get; } = area;

    public TransferImportContext? Seen { get; private set; }

    public Exception? Throw { get; set; }

    public Task<ImportResult> ApplyAsync(TransferImportContext context, CancellationToken ct)
    {
        Seen = context;
        if (Throw is not null) throw Throw;
        return Task.FromResult(ImportResult.From(context.Format,
        [
            new ImportResultRow { Key = "a", Outcome = ImportResultRow.OutcomeCreated },
            new ImportResultRow { Key = "b", Outcome = ImportResultRow.OutcomeSkipped },
        ]));
    }
}

internal static class JobTestSupport
{
    public const string TenantKey = "tenant-1";
    public const string User = "user-1";

    public static readonly DateTime Now = DataTransferTestSupport.Now.UtcDateTime;

    public static FixedTimeProvider Time(DateTime? now = null) => new(new DateTimeOffset(now ?? Now, TimeSpan.Zero));

    public static void SetContext(string userId = User, string tenantId = TenantKey, bool authenticated = true, string originalTenantId = "root-tenant")
        => BlocksContext.SetContext(BlocksContext.Create(
            tenantId: tenantId,
            roles: ["admin"],
            userId: userId,
            isAuthenticated: authenticated,
            requestUri: "http://test",
            organizationId: "org-1",
            expireOn: DateTime.UtcNow.AddHours(1),
            email: "user@x.test",
            permissions: ["perm-a"],
            userName: "user@x.test",
            phoneNumber: string.Empty,
            displayName: string.Empty,
            oauthToken: string.Empty,
            originalTenantId: originalTenantId,
            applicationDomain: string.Empty,
            impersonated: false,
            impersonationSessionId: string.Empty));

    public static DataTransferJob Export(string id, string status = TransferStatuses.Ready, DateTime? createdAt = null, DateTime? expiresAt = null,
        string? fileId = "file-1", string user = User, string tenant = TenantKey, string area = TransferAreas.Scheduler) => new()
    {
        JobId = id,
        TenantId = tenant,
        UserId = user,
        OriginalTenantId = "root-tenant",
        OrganizationId = "org-1",
        Area = area,
        Kind = TransferKinds.Export,
        Status = status,
        ParametersJson = """{"itemIds":["a","b"]}""",
        RequestedCount = 2,
        FileId = fileId,
        FileName = "schedules.json",
        SizeInBytes = 12,
        ItemCount = 2,
        CreatedAt = createdAt ?? Now.AddHours(-1),
        ExpiresAt = expiresAt ?? Now.AddDays(6),
    };

    public static DataTransferJob Import(string id, string status = TransferStatuses.Queued, DateTime? createdAt = null, string user = User,
        string? resultJson = null) => new()
    {
        JobId = id,
        TenantId = TenantKey,
        UserId = user,
        OriginalTenantId = "root-tenant",
        OrganizationId = "org-1",
        Area = TransferAreas.Workflow,
        Kind = TransferKinds.Import,
        Status = status,
        ImportFormat = "blocks.workflow",
        ImportItemsJson = """{"items":[{"name":"a"},{"name":"b"}],"maskedValues":[],"sourceVersion":3}""",
        ImportChoicesJson = """[{"key":"a","action":"create"},{"key":"b","action":"skip"}]""",
        ImportResultJson = resultJson,
        CreatedAt = createdAt ?? Now.AddHours(-1),
        ExpiresAt = (createdAt ?? Now.AddHours(-1)).AddDays(7),
    };

    public static JsonObject Parameters() => new() { ["itemIds"] = new JsonArray("a", "b") };
}
