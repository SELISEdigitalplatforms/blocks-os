using System.Runtime.CompilerServices;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis;
using DataGateway.DomainService.DataSources;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using StackExchange.Redis;

namespace DataGateway.DomainService.Repositories;

public class GqlDbRepository : IGqlDbRepository, IGatewayDatabaseResolver
{
    /// <summary>Redis hash fields of a tenant's data source (data SPEC1 §3.5.8).</summary>
    public const string HashFieldSecretId = nameof(DataServiceConfiguration.DbConnectionSecretId);
    public const string HashFieldDatabaseName = nameof(DataServiceConfiguration.DatabaseName);
    public const string HashFieldConnectionType = "ConnectionType";
    public const string HashFieldVersion = "Version";
    public const string ConnectionTypeDefault = "Default";
    public const string ConnectionTypeCustom = "Custom";

    private const string MatchStage = "$match";
    private const string GroupStage = "$group";

    private readonly IDbContextProvider _dbContextProvider;
    private readonly ICacheClient _cacheClient;
    private readonly IDataSourceClientCache _clientCache;
    private readonly IDataSourceConfigStore _configStore;

    public GqlDbRepository(IDbContextProvider dbContextProvider, ICacheClient cacheClient, IDataSourceClientCache clientCache,
        IDataSourceConfigStore configStore)
    {
        _configStore = configStore;
        _dbContextProvider = dbContextProvider;
        _cacheClient = cacheClient;
        _clientCache = clientCache;
    }



    #region Get


    public async Task<BsonDocument?> GetItemAsync(string collectionName, string id)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var filter = Builders<BsonDocument>.Filter.Eq(GraphQlConstant.DbEntityIdFieldName, id);
        return await GetItemAsync(collectionName, filter);
    }
    public async Task<BsonDocument?> GetItemAsync(string collectionName, FilterDefinition<BsonDocument> filter)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<BsonDocument>(collectionName);
        if (session is null)
            return await collection.Find(filter).FirstOrDefaultAsync();
        using var gate = await GatewayWriteScope.SessionGateAsync();
        var item = await collection.Find(session, filter).FirstOrDefaultAsync();
        gate.Succeeded();
        return item;
    }


    public async Task<List<BsonDocument>> GetItemsAsync(string collectionName,
        FilterDefinition<BsonDocument> filter,
        BsonDocument? sort = null,
        BsonDocument? projection = null,
        int skip = 0,
        int limit = 10)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<BsonDocument>(collectionName);
        if (session is null)
            return await MongoCollectionOperations.GetItemsAsync(collection, filter, sort, projection, skip, limit);
        using var gate = await GatewayWriteScope.SessionGateAsync();
        var items = await Shape(collection.Find(session, filter), sort, projection).Skip(skip).Limit(limit).ToListAsync();
        gate.Succeeded();
        return items;
    }




    /// <inheritdoc />
    public async Task<List<BsonDocument>> GetItemsByPipelineAsync(string collectionName, IReadOnlyList<BsonDocument> pipeline, CancellationToken cancellationToken = default)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<BsonDocument>(collectionName);
        if (session is null)
            return await MongoCollectionOperations.AggregateAsync(collection, null, pipeline, cancellationToken);
        using var gate = await GatewayWriteScope.SessionGateAsync(cancellationToken);
        var items = await MongoCollectionOperations.AggregateAsync(collection, session, pipeline, cancellationToken);
        gate.Succeeded();
        return items;
    }

    /// <inheritdoc />
    public async Task<DocumentBatch> GetItemsBatchAsync(string collectionName,
        BsonDocument filter,
        BsonDocument sort,
        int maxDocs,
        long maxBytes)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        if (maxDocs < 1)
            maxDocs = 1;
        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<RawBsonDocument>(collectionName);
        var options = new FindOptions<RawBsonDocument> { BatchSize = maxDocs, Limit = maxDocs, Sort = sort };
        var batch = new DocumentBatch();
        using var gate = await GatewayWriteScope.SessionGateAsync();
        var rawFilter = new BsonDocumentFilterDefinition<RawBsonDocument>(filter);
        using var cursor = session is null
            ? await collection.FindAsync(rawFilter, options)
            : await collection.FindAsync(session, rawFilter, options);
        gate.Succeeded();
        while (await cursor.MoveNextAsync())
        {
            if (AddUntilFull(cursor.Current.ToList(), batch, maxDocs, maxBytes))
                return batch;
        }
        return batch;
    }

    /// <summary>
    /// Adds one cursor batch's documents to <paramref name="batch"/> until it is full: always at least one doc; never
    /// more than <paramref name="maxBytes"/> read into it. True when full (the rest of the cursor batch is disposed).
    /// </summary>
    private static bool AddUntilFull(List<RawBsonDocument> current, DocumentBatch batch, int maxDocs, long maxBytes)
    {
        for (var i = 0; i < current.Count; i++)
        {
            var raw = current[i];
            var size = raw.Slice.Length;
            var full = batch.Documents.Count > 0 && batch.TotalBytes + size > maxBytes;
            if (!full)
            {
                var bytes = new byte[size];
                raw.Slice.GetBytes(0, bytes, 0, size);
                batch.Add(BsonSerializer.Deserialize<BsonDocument>(bytes), size);
            }
            raw.Dispose();
            if (full || batch.Documents.Count >= maxDocs || batch.TotalBytes >= maxBytes)
            {
                for (var j = i + 1; j < current.Count; j++)
                    current[j].Dispose();
                return true;
            }
        }
        return false;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<IReadOnlyList<BsonDocument>> ReadBatchesAsync(string tenantId, string collectionName, BsonDocument filter,
        BsonDocument sort, BsonDocument? projection, int batchSize, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        var database = await GetDatabaseAsync(tenantId);
        var collection = database.GetCollection<BsonDocument>(collectionName);
        var options = new FindOptions<BsonDocument> { BatchSize = batchSize, Sort = sort, Projection = projection };
        using var cursor = await collection.FindAsync(filter, options, cancellationToken);
        while (await cursor.MoveNextAsync(cancellationToken))
            yield return cursor.Current as IReadOnlyList<BsonDocument> ?? [.. cursor.Current];
    }

    public async Task<long> CountAsync(string collectionName, FilterDefinition<BsonDocument> filter)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<BsonDocument>(collectionName);
        if (session is null)
            return await collection.CountDocumentsAsync(filter);
        using var gate = await GatewayWriteScope.SessionGateAsync();
        var count = await collection.CountDocumentsAsync(session, filter);
        gate.Succeeded();
        return count;
    }

    public async Task<List<BsonValue>> GetDistinctValuesAsync(string collectionName, string fieldName, IReadOnlyCollection<BsonValue> values) =>
        await DistinctValuesAsync(await TargetAsync(), collectionName, fieldName, values, condition: null);

    public async Task<List<BsonValue>> GetDistinctValuesAsync(string collectionName, string fieldName, IReadOnlyCollection<BsonValue> values, BsonDocument condition) =>
        await DistinctValuesAsync(await TargetAsync(), collectionName, fieldName, values, condition);

    // A system entity's collection: always the default database and never the batch's session (spec §6.5, rule 3).
    public Task<List<BsonValue>> GetDistinctValuesInDefaultDatabaseAsync(string collectionName, string fieldName, IReadOnlyCollection<BsonValue> values, BsonDocument? condition) =>
        DistinctValuesAsync(new Target(GetDefaultDatabase(), null), collectionName, fieldName, values, condition);

    public async Task<IReadOnlyList<BsonValue>> GetAccessLookupValuesAsync(string collectionName, string dbFieldName, BsonDocument match, int limit, bool defaultDatabase, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectionName);
        ArgumentException.ThrowIfNullOrWhiteSpace(dbFieldName);
        ArgumentNullException.ThrowIfNull(match);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        // Routed exactly as the Reference rule lookups: a system entity's collection in the default database.
        // A system entity's collection is read outside the batch's session (spec §6.5, rule 3).
        var (database, session) = defaultDatabase ? new Target(GetDefaultDatabase(), null) : await TargetAsync();
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var pipeline = new[]
        {
            new BsonDocument(MatchStage, match),
            new BsonDocument(GroupStage, new BsonDocument("_id", "$" + dbFieldName)),
            new BsonDocument("$limit", limit),
        };
        var collection = database.GetCollection<BsonDocument>(collectionName);
        using var gate = await GatewayWriteScope.SessionGateAsync(session, cancellationToken);
        using var cursor = session is null
            ? await collection.AggregateAsync<BsonDocument>(pipeline, cancellationToken: cancellationToken)
            : await collection.AggregateAsync<BsonDocument>(session, pipeline, cancellationToken: cancellationToken);
        var groups = await cursor.ToListAsync(cancellationToken);
        gate.Succeeded();
        return groups.Select(g => g["_id"]).ToList();
    }

    /// <summary>
    /// The tenant's default database, whatever data source its own records use: where the platform services write the
    /// system entities' collections.
    /// </summary>
    private IMongoDatabase GetDefaultDatabase()
    {
        var tenantId = TenantContext.GetTenantId();
        if (string.IsNullOrWhiteSpace(tenantId))
            tenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty;
        return _dbContextProvider.GetDatabase(tenantId)!;
    }

    private static async Task<List<BsonValue>> DistinctValuesAsync(Target target, string collectionName, string fieldName, IReadOnlyCollection<BsonValue> values, BsonDocument? condition)
    {
        // Chunked so a large bulk insert never builds one oversized $in.
        const int chunkSize = 5000;
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var collection = target.Database.GetCollection<BsonDocument>(collectionName);
        var found = new List<BsonValue>();
        foreach (var chunk in values.Chunk(chunkSize))
        {
            // Without a condition, exactly the lookup sent before rules could have one (G4).
            var filter = ReferenceLookup.Filter(fieldName, chunk, condition);
            if (target.Session is null)
            {
                using var cursor = await collection.DistinctAsync<BsonValue>(fieldName, filter);
                found.AddRange(await cursor.ToListAsync());
            }
            else
            {
                found.AddRange(await DistinctInTransactionAsync(collection, target.Session, fieldName, filter));
            }
        }
        return found;
    }

    /// <summary>
    /// <c>distinct</c> is not allowed in a transaction (spec §6.5): the same values through <c>$match</c>, <c>$unwind</c>
    /// (a list field yields its elements, as <c>distinct</c> does) and <c>$group</c>.
    /// </summary>
    private static async Task<List<BsonValue>> DistinctInTransactionAsync(IMongoCollection<BsonDocument> collection, IClientSessionHandle session, string fieldName, FilterDefinition<BsonDocument> filter)
    {
        var rendered = filter.Render(new RenderArgs<BsonDocument>(
            BsonSerializer.SerializerRegistry.GetSerializer<BsonDocument>(),
            BsonSerializer.SerializerRegistry));
        var pipeline = new[]
        {
            new BsonDocument(MatchStage, rendered),
            new BsonDocument("$unwind", new BsonDocument { { "path", "$" + fieldName }, { "preserveNullAndEmptyArrays", false } }),
            new BsonDocument(GroupStage, new BsonDocument("_id", "$" + fieldName)),
        };
        using var gate = await GatewayWriteScope.SessionGateAsync();
        using var cursor = await collection.AggregateAsync<BsonDocument>(session, pipeline);
        var groups = await cursor.ToListAsync();
        gate.Succeeded();
        return groups.Select(g => g["_id"]).ToList();
    }

    /// <summary>The optional projection and sort of a list read, as <c>MongoCollectionOperations.GetItemsAsync</c> applies them.</summary>
    private static IFindFluent<BsonDocument, BsonDocument> Shape(IFindFluent<BsonDocument, BsonDocument> query, BsonDocument? sort, BsonDocument? projection)
    {
        if (projection != null)
            query = query.Project(projection);
        if (sort != null)
            query = query.Sort(sort);
        return query;
    }

    public async Task<(List<BsonDocument> items, long count)> GetItemsWithCountAsync(string collectionName,
        FilterDefinition<BsonDocument> filter,
        BsonDocument? sort = null,
        BsonDocument? projection = null,
        int skip = 0,
        int limit = 10)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var (db, session) = await TargetAsync();
        var collection = db.GetCollection<BsonDocument>(collectionName);
        if (session is null)
            return await MongoCollectionOperations.GetItemsWithCountAsync(collection, filter, sort, projection, skip, limit);
        using var gate = await GatewayWriteScope.SessionGateAsync();
        var query = Shape(collection.Find(session, filter), sort, projection);
        var count = await query.CountDocumentsAsync();
        var items = await query.Skip(skip).Limit(limit).ToListAsync();
        gate.Succeeded();
        return (items, count);
    }

    #endregion

    #region Insert


    public async Task<BsonDocument> InsertAsync(string collectionName, BsonDocument data)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<BsonDocument>(collectionName);
        if (session is null)
            return await MongoCollectionOperations.InsertAsync(collection, data);
        using var gate = await GatewayWriteScope.SessionGateAsync();
        await collection.InsertOneAsync(session, data);
        gate.Succeeded();
        return data;
    }

    public async Task<BulkActionResponse> InsertManyAsync(string collectionName, List<BsonDocument> data)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        if (data == null || data.Count == 0)
            return new BulkActionResponse { Acknowledged = true, TotalImpactedData = 0 };

        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<BsonDocument>(collectionName);
        if (session is null)
        {
            await collection.InsertManyAsync(data);
        }
        else
        {
            using var gate = await GatewayWriteScope.SessionGateAsync();
            await collection.InsertManyAsync(session, data);
            gate.Succeeded();
        }
        var itemIds = data
            .Where(d => d.Contains(GraphQlConstant.DbEntityIdFieldName))
            .Select(d => d[GraphQlConstant.DbEntityIdFieldName].ToString() ?? string.Empty)
            .ToList();
        return new BulkActionResponse
        {
            Acknowledged = true,
            TotalImpactedData = data.Count,
            ItemIds = itemIds
        };
    }

    #endregion

    #region Update



    public async Task<ActionResponse> UpdateAsync(string collectionName,
        BsonDocument filter,
        BsonDocument data)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<BsonDocument>(collectionName);
        if (session is null)
            return await MongoCollectionOperations.UpdateOneAsync(collection, filter, data);
        using var gate = await GatewayWriteScope.SessionGateAsync();
        var result = await collection.UpdateOneAsync(session, filter, new BsonDocument("$set", data));
        gate.Succeeded();
        return new ActionResponse { Acknowledged = result.IsAcknowledged, TotalImpactedData = result.ModifiedCount };
    }
    public async Task<ActionResponse> UpdateManyAsync(string collectionName,
            BsonDocument filter,
            BsonDocument data)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<BsonDocument>(collectionName);
        if (session is null)
            return await MongoCollectionOperations.UpdateManyAsync(collection, filter, data);
        using var gate = await GatewayWriteScope.SessionGateAsync();
        var result = await collection.UpdateManyAsync(session, filter, new BsonDocument("$set", data));
        gate.Succeeded();
        return new ActionResponse { Acknowledged = result.IsAcknowledged, TotalImpactedData = result.ModifiedCount };
    }
    #endregion

    #region Delete


    public async Task<ActionResponse> DeleteAsync(string collectionName, BsonDocument filter)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<BsonDocument>(collectionName);
        if (session is null)
            return await MongoCollectionOperations.DeleteOneAsync(collection, filter);
        using var gate = await GatewayWriteScope.SessionGateAsync();
        var result = await collection.DeleteOneAsync(session, filter);
        gate.Succeeded();
        return new ActionResponse { Acknowledged = result.IsAcknowledged, TotalImpactedData = result.DeletedCount };
    }
    public async Task<ActionResponse> DeleteManyAsync(string collectionName, BsonDocument filter)
    {
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Database);
        var (database, session) = await TargetAsync();
        var collection = database.GetCollection<BsonDocument>(collectionName);
        if (session is null)
            return await MongoCollectionOperations.DeleteManyAsync(collection, filter);
        using var gate = await GatewayWriteScope.SessionGateAsync();
        var result = await collection.DeleteManyAsync(session, filter);
        gate.Succeeded();
        return new ActionResponse { Acknowledged = result.IsAcknowledged, TotalImpactedData = result.DeletedCount };
    }

    #endregion

    #region Aggregation

    public async Task<List<CollectionsDataCount>> GetCollectionsDataCount(Dictionary<string, string> collectionToSchemaNameMap, FilterDefinition<BsonDocument>? filter = null)
    {
        var (database, session) = await TargetAsync();

        var result = new List<CollectionsDataCount>();

        if (collectionToSchemaNameMap == null || !collectionToSchemaNameMap.Any())
            return result;

        // Render filter to BsonDocument if provided
        var filterBson = filter?.Render(new RenderArgs<BsonDocument>(
            BsonSerializer.SerializerRegistry.GetSerializer<BsonDocument>(),
            BsonSerializer.SerializerRegistry));

        var firstCollectionName = collectionToSchemaNameMap.Keys.First();

        var firstCollection = database.GetCollection<BsonDocument>(firstCollectionName);

        // Build aggregation pipeline for all collections in a single query
        var pipeline = GetUnionPipelines(collectionToSchemaNameMap, filterBson);

        // Execute aggregation - single database round trip
        using var gate = await GatewayWriteScope.SessionGateAsync();
        var cursor = session is null
            ? await firstCollection.AggregateAsync<BsonDocument>(pipeline)
            : await firstCollection.AggregateAsync<BsonDocument>(session, pipeline);
        var aggregateResults = await cursor.ToListAsync();
        gate.Succeeded();

        // Convert results to list of CollectionCount using SchemaName
        result = BuildCollectionDataCounts(aggregateResults, collectionToSchemaNameMap);

        return result;
    }

    #endregion

    /// <summary>
    /// Resolves the MongoDB database for the project being served by the current request. Runs on every
    /// repository call and reads the tenant's Redis hash each time. Hash shape (written by the config service):
    /// <c>DbConnectionSecretId</c>, <c>DatabaseName</c>, <c>ConnectionType</c> (<c>Default</c>/<c>Custom</c>), <c>Version</c>.
    /// <list type="bullet">
    /// <item><c>Default</c> → the tenant's Blocks DB + release any open BYO client.</item>
    /// <item><c>Custom</c> → <see cref="IDataSourceClientCache"/> (the secret is read only on a miss).</item>
    /// <item>no hash, or a hash without those fields → rebuilt from the root doc + secret value (and written back);
    /// a missing root doc is created first (default doc + secret). Any failure fails closed.</item>
    /// </list>
    /// </summary>
    private Task<IMongoDatabase> GetDatabaseAsync()
    {
        var tenantId = TenantContext.GetTenantId();
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            tenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty;
        }

        return GetDatabaseAsync(tenantId);
    }

    /// <summary>The database of <paramref name="tenantId"/>, routed as <see cref="GetDatabaseAsync()"/> describes.</summary>
    private async Task<IMongoDatabase> GetDatabaseAsync(string tenantId)
    {

        if (string.IsNullOrWhiteSpace(tenantId))
            return _dbContextProvider.GetDatabase(tenantId)!;

        var route = await GetRouteAsync(tenantId);
        if (route.IsCustom)
            return await _clientCache.GetAsync(tenantId, route.SecretId, route.Version, route.DatabaseName, RequestAborted());

        _clientCache.Release(tenantId);
        return _dbContextProvider.GetDatabase(tenantId)!;
    }

    /// <summary>Where a data call runs: the database and, inside a batch transaction, its session.</summary>
    private readonly record struct Target(IMongoDatabase Database, IClientSessionHandle? Session);

    /// <summary>
    /// Inside a batch (<see cref="GatewayWriteScope"/>) the pinned database and the transaction's session, if any;
    /// outside one exactly today's per-call resolution and no session.
    /// </summary>
    private async Task<Target> TargetAsync()
    {
        var scope = GatewayWriteScope.Current;
        return scope is null
            ? new Target(await GetDatabaseAsync(), null)
            : new Target(scope.Database, scope.Session);
    }

    /// <inheritdoc />
    Task<IMongoDatabase> IGatewayDatabaseResolver.ResolveDatabaseAsync() => GetDatabaseAsync();

    private static CancellationToken RequestAborted()
    {
        try
        {
            return BlocksHttpContextAccessor.Instance?.HttpContext?.RequestAborted ?? CancellationToken.None;
        }
        catch
        {
            return CancellationToken.None;
        }
    }

    private async Task<DataSourceRoute> GetRouteAsync(string tenantId)
    {
        var hash = (await _cacheClient.GetHashValueAsync(tenantId) ?? []).ToDictionary(
            kv => kv.Name.ToString(),
            kv => kv.Value.ToString());

        if (hash.TryGetValue(HashFieldSecretId, out var secretId) && !string.IsNullOrWhiteSpace(secretId)
            && hash.TryGetValue(HashFieldConnectionType, out var type)
            && (type == ConnectionTypeDefault || type == ConnectionTypeCustom))
        {
            return new DataSourceRoute(
                type == ConnectionTypeCustom,
                secretId,
                hash.TryGetValue(HashFieldDatabaseName, out var name) ? name : string.Empty,
                hash.TryGetValue(HashFieldVersion, out var version) ? version : string.Empty);
        }

        return await _configStore.LoadAsync(tenantId);
    }

    private static List<BsonDocument> GetInitialPipeline(Dictionary<string, string> collectionToSchemaNameMap, BsonDocument? filterBson = null)
    {
        var pipeline = new List<BsonDocument>();

        var firstCollName = collectionToSchemaNameMap.Keys.First();

        if (filterBson != null)
        {
            pipeline.Add(new BsonDocument(MatchStage, filterBson));
        }

        pipeline.Add(new BsonDocument("$count", "count"));
        pipeline.Add(new BsonDocument("$addFields", new BsonDocument("collectionName", firstCollName)));

        return pipeline;
    }

    private static List<BsonDocument> GetUnionPipelines(Dictionary<string, string> collectionToSchemaNameMap, BsonDocument? filterBson = null)
    {
        var pipeline = GetInitialPipeline(collectionToSchemaNameMap, filterBson);

        var unionPipelines = new List<BsonDocument>();

        foreach (var collName in collectionToSchemaNameMap.Keys.Skip(1))
        {
            var unionPipeline = new BsonArray();

            if (filterBson != null)
            {
                unionPipeline.Add(new BsonDocument(MatchStage, filterBson));
            }

            unionPipeline.Add(new BsonDocument("$count", "count"));
            unionPipeline.Add(new BsonDocument("$addFields", new BsonDocument("collectionName", collName)));

            unionPipelines.Add(new BsonDocument("$unionWith", new BsonDocument
            {
                { "coll", collName },
                { "pipeline", unionPipeline }
            }));
        }

        pipeline.AddRange(unionPipelines);

        return pipeline;
    }

    private static List<CollectionsDataCount> BuildCollectionDataCounts(List<BsonDocument> aggregateResults, Dictionary<string, string> collectionToSchemaNameMap)
    {
        var result = new List<CollectionsDataCount>();

        foreach (var doc in aggregateResults)
        {
            var collName = doc.GetValue("collectionName", BsonNull.Value).AsString;
            var count = doc.GetValue("count", 0).ToInt64();

            if (!string.IsNullOrEmpty(collName) && count > 0 && collectionToSchemaNameMap.ContainsKey(collName))
            {
                result.Add(new CollectionsDataCount
                {
                    CollectionName = collectionToSchemaNameMap[collName],
                    SchemaName = collName,
                    Count = count
                });
            }
        }

        return result;
    }
}
