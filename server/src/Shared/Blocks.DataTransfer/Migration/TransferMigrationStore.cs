using Blocks.Genesis;
using MongoDB.Driver;

namespace Blocks.DataTransfer.Migration;

/// <summary>
/// Migration records, in the database of the place the migration was started from (the record's tenant), so every worker
/// part can update its step wherever it runs.
/// </summary>
public interface ITransferMigrationStore
{
    Task InsertAsync(string recordTenantId, TransferMigrationRecord record, CancellationToken ct);

    Task<TransferMigrationRecord?> GetAsync(string recordTenantId, string migrationId, CancellationToken ct);

    /// <summary>Replaces step <paramref name="index"/> and the migration's status.</summary>
    Task SaveStepAsync(string recordTenantId, string migrationId, int index, TransferMigrationStepRecord step, string status, CancellationToken ct);

    /// <summary>The newest migrations of a project group, newest first.</summary>
    Task<IReadOnlyList<TransferMigrationRecord>> ListAsync(string recordTenantId, string tenantGroupId, int limit, CancellationToken ct);
}

public sealed class TransferMigrationStore(IDbContextProvider dbContextProvider) : ITransferMigrationStore
{
    public const string Collection = "EnvironmentMigrations";

    static TransferMigrationStore()
    {
        if (!MongoDB.Bson.Serialization.BsonClassMap.IsClassMapRegistered(typeof(TransferMigrationRecord)))
        {
            MongoDB.Bson.Serialization.BsonClassMap.RegisterClassMap<TransferMigrationRecord>(map =>
            {
                map.AutoMap();
                map.MapIdMember(r => r.Id);
                map.SetIgnoreExtraElements(true);
            });
        }

        if (!MongoDB.Bson.Serialization.BsonClassMap.IsClassMapRegistered(typeof(TransferMigrationStepRecord)))
        {
            MongoDB.Bson.Serialization.BsonClassMap.RegisterClassMap<TransferMigrationStepRecord>(map =>
            {
                map.AutoMap();
                map.SetIgnoreExtraElements(true);
            });
        }
    }

    private IMongoCollection<TransferMigrationRecord> Records(string tenantId) =>
        dbContextProvider.GetDatabase(tenantId).GetCollection<TransferMigrationRecord>(Collection);

    public Task InsertAsync(string recordTenantId, TransferMigrationRecord record, CancellationToken ct) =>
        Records(recordTenantId).InsertOneAsync(record, cancellationToken: ct);

    public async Task<TransferMigrationRecord?> GetAsync(string recordTenantId, string migrationId, CancellationToken ct) =>
        await Records(recordTenantId).Find(r => r.Id == migrationId).FirstOrDefaultAsync(ct).ConfigureAwait(false);

    public Task SaveStepAsync(string recordTenantId, string migrationId, int index, TransferMigrationStepRecord step, string status, CancellationToken ct)
    {
        var update = Builders<TransferMigrationRecord>.Update
            .Set($"{nameof(TransferMigrationRecord.Steps)}.{index}", step)
            .Set(r => r.Status, status);
        return Records(recordTenantId).UpdateOneAsync(r => r.Id == migrationId, update, cancellationToken: ct);
    }

    public async Task<IReadOnlyList<TransferMigrationRecord>> ListAsync(string recordTenantId, string tenantGroupId, int limit, CancellationToken ct) =>
        await Records(recordTenantId).Find(r => r.TenantGroupId == tenantGroupId)
            .SortByDescending(r => r.CreatedDate)
            .Limit(limit)
            .ToListAsync(ct).ConfigureAwait(false);
}
