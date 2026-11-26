using Blocks.Genesis.DataAccess.Lookups;
using DataGateway.DomainService.Repositories;
using MongoDB.Bson;

namespace DataGateway.DomainService.Gateway;

/// <summary>
/// Runs the gateway's access lookups (cross-schema access rules) through <see cref="IGqlDbRepository"/>, so they read
/// where the gateway reads the tenant's records: a tenant schema's collection on the tenant's data source (custom ones
/// included), a system entity's collection in the tenant's default database, as the Reference rule lookups do.
/// Genesis registers its own <see cref="IAccessLookupRunner"/> for <c>DataAccessResolver</c>; this one is used only by
/// <see cref="AccessLookupStep"/> and is registered as itself.
/// </summary>
public sealed class GatewayAccessLookupRunner(IGqlDbRepository repository) : IAccessLookupRunner
{
    private readonly IGqlDbRepository _repository = repository ?? throw new ArgumentNullException(nameof(repository));

    /// <inheritdoc />
    public Task<IReadOnlyList<BsonValue>> RunAsync(AccessLookupQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return _repository.GetAccessLookupValuesAsync(query.CollectionName, query.DbFieldName, query.Match, query.Limit,
            defaultDatabase: query.IsSystemEntity, cancellationToken);
    }
}
