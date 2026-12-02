using Blocks.Genesis;
using Blocks.DataAccess;
using Functions.DomainService.Utils;
using MongoDB.Bson;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Logic;

namespace Functions.DomainService.Repositories
{
    /// <inheritdoc cref="IFunctionRepository"/>
    public class FunctionRepository : IFunctionRepository
    {
        private readonly IDbContextProvider _dbContextProvider;

        // Indexes are ensured once per tenant database, not once per process: each tenant is a
        // separate Mongo database, so a single flag on the (singleton) repository instance
        // would only ever cover the first tenant it happened to see.
        private readonly HashSet<string> _indexedTenants = [];
        private readonly Lock _indexGate = new();

        private readonly IBlocksDataAccess _dataAccess;

        public FunctionRepository(IDbContextProvider dbContextProvider, IBlocksDataAccess dataAccess)
        {
            _dbContextProvider = dbContextProvider;
            _dataAccess = dataAccess;
        }

        private Task<ReadScope<FunctionEntity>> ReadAsync(string tenantId, FilterDefinition<FunctionEntity> filter, string callSite, bool useProjection = true) =>
            _dataAccess.ReadAsync(LogicSchemas.FunctionEntity, filter, $"FunctionRepository.{callSite}", tenantId, useProjection);

        private IMongoCollection<FunctionEntity> Collection(string tenantId)
            => _dbContextProvider.GetCollection<FunctionEntity>(tenantId, FunctionsConstants.FunctionsCollection);

        /// <summary>A live function: no tombstone. Eq-null also matches documents written before the field existed.</summary>
        private static FilterDefinition<FunctionEntity> Live(string functionId) =>
            Builders<FunctionEntity>.Filter.Eq(f => f.ItemId, functionId) & NotDeleted;

        private static readonly FilterDefinition<FunctionEntity> NotDeleted =
            Builders<FunctionEntity>.Filter.Eq(f => f.Deletion, null);

        private async Task EnsureIndexesAsync(string tenantId, CancellationToken cancellationToken)
        {
            lock (_indexGate)
            {
                if (!_indexedTenants.Add(tenantId)) return;
            }

            // A function is addressed by its ItemId everywhere — the management API, the
            // workflow node and the public /api/fn/{functionId} route — so there is no
            // second name to keep unique and _id already covers identity.
            var keys = Builders<FunctionEntity>.IndexKeys;
            await Collection(tenantId).Indexes.CreateManyAsync(
                [
                    new CreateIndexModel<FunctionEntity>(keys.Ascending(f => f.Status)),
                    // The list's two sorts. Without these Mongo sorts the whole matched set in
                    // memory, which is fine for a handful of functions and fails at the 32 MB
                    // sort limit for a tenant with many.
                    new CreateIndexModel<FunctionEntity>(keys.Descending(f => f.LastUpdatedDate)),
                    new CreateIndexModel<FunctionEntity>(keys.Ascending(f => f.Name)),
                    // The backstop sweep's "tombstones, oldest first". Sparse: live functions,
                    // which are nearly all of them, carry no entry.
                    new CreateIndexModel<FunctionEntity>(
                        keys.Ascending("Deletion.RequestedAt"),
                        new CreateIndexOptions { Sparse = true }),
                ],
                cancellationToken);
        }

        /// <summary>
        /// The list's sort choice. Only fields of the function itself are sortable, so one query
        /// still serves the page — "last run" lives in the run-stats collection and would need a
        /// lookup. Anything unrecognised (including null) keeps the default, newest-updated first.
        /// </summary>
        public static SortDefinition<FunctionEntity> SortFor(string? sortBy) =>
            string.Equals(sortBy, "Name", StringComparison.OrdinalIgnoreCase)
                ? Builders<FunctionEntity>.Sort.Ascending(f => f.Name)
                : Builders<FunctionEntity>.Sort.Descending(f => f.LastUpdatedDate);

        public async Task<(IReadOnlyList<FunctionEntity> Items, long TotalCount)> GetAllAsync(
            string tenantId, string? searchKey, string? status, string? sortBy,
            int pageNumber, int pageSize, CancellationToken cancellationToken = default)
        {
            await EnsureIndexesAsync(tenantId, cancellationToken);

            var builder = Builders<FunctionEntity>.Filter;
            var filter = NotDeleted;

            if (!string.IsNullOrWhiteSpace(searchKey))
            {
                filter &= builder.Regex(f => f.Name, new BsonRegularExpression(searchKey, "i"));
            }
            if (!string.IsNullOrWhiteSpace(status) &&
                Enum.TryParse<FunctionStatus>(status, ignoreCase: true, out var parsedStatus))
            {
                filter &= builder.Eq(f => f.Status, parsedStatus);
            }

            var collection = Collection(tenantId);
            // Own projection (no Source) is kept for the list; only the resolver row filter is added.
            var scope = await ReadAsync(tenantId, filter, "GetAll", useProjection: false);
            if (!scope.Granted) return ([], 0);
            filter = scope.Filter;
            var totalCount = await collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
            // The list shows name, status, version and counters — never the code. Source carries
            // index.js (up to 2 MB), package.json and the lockfile, so projecting it away keeps
            // a page of the list small regardless of how large the tenants' functions are.
            var sort = SortFor(sortBy);

            var items = await collection.Find(filter)
                .Project<FunctionEntity>(Builders<FunctionEntity>.Projection.Exclude(f => f.Source))
                .Sort(sort)
                .Skip(Math.Max(0, pageNumber) * Math.Max(1, pageSize))
                .Limit(Math.Max(1, pageSize))
                .ToListAsync(cancellationToken);

            return (scope.ForView(items), totalCount);
        }

        public async Task<FunctionEntity?> GetByIdAsync(string tenantId, string functionId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(functionId)) return null;
            var scope = await ReadAsync(tenantId, Live(functionId), "GetById");
            return scope.Granted ? await scope.Apply(Collection(tenantId)).FirstOrDefaultAsync(cancellationToken) : null;
        }
    }
}
