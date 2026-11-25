using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Lookups;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Models;
using HotChocolate.Resolvers;

namespace DataGateway.DomainService.Services;

public interface IQueryService
{
    Task<QueryResponse<Dictionary<string, object>>> GetDataAsync(
    IResolverContext ctx,
    SchemaDefinitionExtended schema);

    /// <summary>
    /// As <see cref="GetDataAsync(IResolverContext, SchemaDefinitionExtended)"/>, for a schema with cross-schema access
    /// rules (EXISTS_IN / NOT_EXISTS_IN): <paramref name="lookupTargets"/> are where they look, checked against the
    /// schemas of the same build. Without them the rules are checked against the schema itself only.
    /// </summary>
    Task<QueryResponse<Dictionary<string, object>>> GetDataAsync(
        IResolverContext ctx,
        SchemaDefinitionExtended schema,
        AccessLookupTargets? lookupTargets);
}