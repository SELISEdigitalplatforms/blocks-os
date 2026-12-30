using DataGateway.DomainService.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DataGateway.DomainService.Repositories;

public interface IGqlDbRepository
{

    Task<BsonDocument?> GetItemAsync(string collectionName, string id);
    Task<BsonDocument?> GetItemAsync(string collectionName, FilterDefinition<BsonDocument> filter);
    Task<List<BsonDocument>> GetItemsAsync(string collectionName,
        FilterDefinition<BsonDocument> filter,
        BsonDocument? sort = null,
        BsonDocument? projection = null,
        int skip = 0,
        int limit = 10);

    /// <summary>
    /// Reads one bulk-delete batch with a cursor: <c>Find(filter).Sort(sort).Limit(maxDocs)</c>,
    /// <c>BatchSize = maxDocs</c>. Stops at <paramref name="maxDocs"/> docs or when the BSON bytes read
    /// reach <paramref name="maxBytes"/> (always at least one doc; a doc that would pass the cap is left
    /// for the next read). Returns the docs and their BSON sizes (data SPEC1 §3.3b).
    /// </summary>
    Task<DocumentBatch> GetItemsBatchAsync(string collectionName,
        BsonDocument filter,
        BsonDocument sort,
        int maxDocs,
        long maxBytes);

    /// <summary>Number of documents matching <paramref name="filter"/> (a scan; call only when needed).</summary>
    Task<long> CountAsync(string collectionName, FilterDefinition<BsonDocument> filter);

    /// <summary>
    /// Which of <paramref name="values"/> occur in <paramref name="fieldName"/> of <paramref name="collectionName"/>:
    /// a distinct over <c>{ field: { $in: values } }</c>, so a value shared by many documents is returned once.
    /// </summary>
    Task<List<BsonValue>> GetDistinctValuesAsync(string collectionName, string fieldName, IReadOnlyCollection<BsonValue> values);

    /// <summary>
    /// As <see cref="GetDistinctValuesAsync(string, string, IReadOnlyCollection{BsonValue})"/>, counting only the rows that
    /// also match <paramref name="condition"/> (a Reference or Must not exist in rule's filter and deleted-rows clause).
    /// <see cref="GqlDbRepository"/> implements it. A repository that doesn't refuses the write rather than checking the
    /// rule without its condition.
    /// </summary>
    Task<List<BsonValue>> GetDistinctValuesAsync(string collectionName, string fieldName, IReadOnlyCollection<BsonValue> values, BsonDocument condition) =>
        throw new NotSupportedException($"{GetType().Name} can't look values up with a condition.");

    /// <summary>
    /// The same lookup on a system entity's collection. The platform services write those into the tenant's default
    /// database, so it is read there even when the tenant's own records live on a custom data source.
    /// </summary>
    Task<List<BsonValue>> GetDistinctValuesInDefaultDatabaseAsync(string collectionName, string fieldName, IReadOnlyCollection<BsonValue> values, BsonDocument? condition) =>
        throw new NotSupportedException($"{GetType().Name} can't look values up in the default database.");

    /// <summary>
    /// An access lookup (cross-schema access policy rule): the distinct values of <paramref name="dbFieldName"/> among the
    /// rows of <paramref name="collectionName"/> matching <paramref name="match"/>, at most <paramref name="limit"/> of
    /// them, as stored. No policy of the caller is applied. <paramref name="defaultDatabase"/> reads the tenant's default
    /// database (a system entity's collection) as <see cref="GetDistinctValuesInDefaultDatabaseAsync"/> does; otherwise
    /// the tenant's own data source, as <see cref="GetDistinctValuesAsync(string, string, IReadOnlyCollection{BsonValue})"/>.
    /// A repository that doesn't implement it refuses the lookup, so the request fails rather than skipping the rule.
    /// </summary>
    Task<IReadOnlyList<BsonValue>> GetAccessLookupValuesAsync(string collectionName, string dbFieldName, BsonDocument match, int limit, bool defaultDatabase, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{GetType().Name} can't run access lookups.");

    /// <summary>
    /// A list read that sorts on computed keys (spec #312 §6.4): runs <paramref name="pipeline"/> as one aggregation
    /// with <c>allowDiskUse</c>, on the same data source and session as <see cref="GetItemsAsync"/>. A repository that
    /// doesn't implement it refuses the read rather than sorting on the stored values.
    /// </summary>
    Task<List<BsonDocument>> GetItemsByPipelineAsync(string collectionName, IReadOnlyList<BsonDocument> pipeline, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{GetType().Name} can't run a sorted aggregation.");

    /// <summary>
    /// Reads every document of <paramref name="collectionName"/> matching <paramref name="filter"/> with one cursor
    /// (spec #345 P2): sorted by <paramref name="sort"/>, <paramref name="projection"/> applied by the database, at most
    /// <paramref name="batchSize"/> documents per batch, no skip and no limit. Yields each cursor batch as the database
    /// returns it, so a caller that is done with a batch before asking for the next holds one batch at a time.
    /// Always <paramref name="tenantId"/>'s own data source (Default or Custom), never the request's, and outside any
    /// batch transaction. A repository that doesn't implement it refuses the read.
    /// </summary>
    IAsyncEnumerable<IReadOnlyList<BsonDocument>> ReadBatchesAsync(string tenantId, string collectionName, BsonDocument filter,
        BsonDocument sort, BsonDocument? projection, int batchSize, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"{GetType().Name} can't stream a collection.");

    Task<(List<BsonDocument> items, long count)> GetItemsWithCountAsync(string collectionName,
        FilterDefinition<BsonDocument> filter,
        BsonDocument? sort = null,
        BsonDocument? projection = null,
        int skip = 0,
        int limit = 10);


    Task<BsonDocument> InsertAsync(string collectionName, BsonDocument data);
    Task<BulkActionResponse> InsertManyAsync(string collectionName, List<BsonDocument> data);

    Task<ActionResponse> UpdateAsync(string collectionName, BsonDocument filter, BsonDocument data);
    Task<ActionResponse> UpdateManyAsync(string collectionName, BsonDocument filter, BsonDocument data);

    Task<ActionResponse> DeleteAsync(string collectionName, BsonDocument filter);

    Task<List<CollectionsDataCount>> GetCollectionsDataCount(Dictionary<string, string> collectionToSchemaNameMap, FilterDefinition<BsonDocument>? filter = null);
    
    Task<ActionResponse> DeleteManyAsync(string collectionName, BsonDocument filter);

}

/// <summary>Docs of one bulk-delete batch with their BSON sizes (from the read; no second ToBson()).</summary>
public sealed class DocumentBatch
{
    public List<BsonDocument> Documents { get; } = new();
    public List<int> Sizes { get; } = new();
    public long TotalBytes { get; private set; }

    public void Add(BsonDocument document, int size)
    {
        Documents.Add(document);
        Sizes.Add(size);
        TotalBytes += size;
    }
}
