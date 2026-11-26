using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Lookups;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using HotChocolate.Resolvers;
using Blocks.Genesis.DataAccess.Rules;

namespace DataGateway.DomainService.Services;

public interface IMutationService
{

    /// <param name="references">Reference rule targets of the schema build; null skips the reference check.</param>
    Task<ActionResponse> InsertAsync(
SchemaDefinitionExtended schema,
IResolverContext context,
InputObjectType inputType,
ReferenceTargets? references = null);


    Task<ActionResponse> UpdateAsync(
    SchemaDefinitionExtended schema,
    IResolverContext context,
    InputObjectType inputType,
    ReferenceTargets? references = null);


    Task<ActionResponse> DeleteAsync(
    SchemaDefinitionExtended schema,
    IResolverContext context,
    InputObjectType inputType);

    Task<ActionResponse> BulkDeleteAsync(
        SchemaDefinitionExtended schema,
        IResolverContext context,
        InputObjectType inputType);

    Task<BulkActionResponse> BulkInsertAsync(
        SchemaDefinitionExtended schema,
        IResolverContext context,
        InputObjectType inputType,
        ReferenceTargets? references = null);

    Task<ActionResponse> BulkUpdateAsync(
        SchemaDefinitionExtended schema,
        IResolverContext context,
        InputObjectType inputType,
        ReferenceTargets? references = null);

    // For a schema with cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN): the same operations, with
    // lookupTargets, where those rules look, checked against the schemas of the same build. Without them (the
    // overloads above) the rules are checked against the schema itself only.

    Task<ActionResponse> InsertAsync(
        SchemaDefinitionExtended schema,
        IResolverContext context,
        InputObjectType inputType,
        ReferenceTargets? references,
        AccessLookupTargets? lookupTargets);

    Task<ActionResponse> UpdateAsync(
        SchemaDefinitionExtended schema,
        IResolverContext context,
        InputObjectType inputType,
        ReferenceTargets? references,
        AccessLookupTargets? lookupTargets);

    Task<ActionResponse> DeleteAsync(
        SchemaDefinitionExtended schema,
        IResolverContext context,
        InputObjectType inputType,
        AccessLookupTargets? lookupTargets);

    Task<ActionResponse> BulkDeleteAsync(
        SchemaDefinitionExtended schema,
        IResolverContext context,
        InputObjectType inputType,
        AccessLookupTargets? lookupTargets);

    Task<BulkActionResponse> BulkInsertAsync(
        SchemaDefinitionExtended schema,
        IResolverContext context,
        InputObjectType inputType,
        ReferenceTargets? references,
        AccessLookupTargets? lookupTargets);

    Task<ActionResponse> BulkUpdateAsync(
        SchemaDefinitionExtended schema,
        IResolverContext context,
        InputObjectType inputType,
        ReferenceTargets? references,
        AccessLookupTargets? lookupTargets);
}