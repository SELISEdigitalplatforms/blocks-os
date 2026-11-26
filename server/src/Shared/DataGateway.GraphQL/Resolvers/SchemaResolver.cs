using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Lookups;
using DataGateway.DomainService.GraphTypes;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Middlewares;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Services;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using Microsoft.Extensions.Logging;
using Blocks.Genesis.DataAccess.Rules;

namespace DataGateway.DomainService.Resolvers;

/// <summary>
/// Adds each entity's root fields and their resolvers. <c>lookupTargets</c> are where the schema's cross-schema access
/// rules (EXISTS_IN / NOT_EXISTS_IN) look, built with the schema build (null for a schema without such rules): every
/// root field of the schema hands them to the service, which resolves the rules before the engine runs. A schema
/// without such rules calls the services exactly as before.
/// </summary>
public class SchemaResolver
{
    private readonly IMutationService _mutationService;
    private readonly IQueryService _queryService;

    public SchemaResolver(IMutationService mutationService,
        IQueryService queryService)
    {
        _mutationService = mutationService;
        _queryService = queryService;
    }

    public void ResolveQuerySchema(
        IObjectTypeDescriptor descriptor,
        SchemaDefinitionExtended schema,
        Dictionary<string, QueryOutputType> dynamicTypes,
        EntityFilterInputType filterInputType,
        AccessLookupTargets? lookupTargets = null)
    {
        var schemaName = schema.GetSchemaNameForProject();
        var fieldName = $"get{schemaName}s";
        var responseType = new QueryResponseType(schemaName, dynamicTypes[schemaName]);

        descriptor.Field(fieldName)
            .UseReadSchemaAccess(schema)
            .Argument(GraphQlConstant.InputFieldName, a => a.Type<QueryInputType>().Description("Use where, order, and paging instead"))
            .Argument(GraphQlConstant.WhereFieldName, a => a.Type(filterInputType).Description("Filter the results by a MongoDB filter document."))
            .Argument(GraphQlConstant.OrderFieldName, a => a.Type(new ListTypeNode(new NonNullTypeNode(new NamedTypeNode("DynamicSortInput")))).Description("Sort the results by a list of dynamic sort input."))
            .Argument(GraphQlConstant.PagingFieldName, a => a.Type<PaginationInputType>().Description("Paginate the results by a page number and page size."))
            .Type(responseType)
            .Resolve(async (IResolverContext ctx) => lookupTargets is null
                ? await _queryService.GetDataAsync(ctx, schema)
                : await _queryService.GetDataAsync(ctx, schema, lookupTargets));
    }

    public void ResolveInsertSchema(
        IObjectTypeDescriptor descriptor,
        SchemaDefinitionExtended schema,
        InputObjectType inputType,
        ReferenceTargets? references = null,
        AccessLookupTargets? lookupTargets = null)
    {
        var schemaName = schema.GetSchemaNameForProject();
        var fieldName = $"insert{schemaName}";

        descriptor.Field(fieldName)
            .UseWriteSchemaAccess(schema)
            .Argument(GraphQlConstant.InputFieldName, a => a.Type(inputType).Description("The input data to insert."))
            .Type<ObjectType<ActionResponse>>()
            .Resolve(async ctx => lookupTargets is null
                ? await _mutationService.InsertAsync(schema, ctx, inputType, references)
                : await _mutationService.InsertAsync(schema, ctx, inputType, references, lookupTargets));
    }

    public void ResolveUpdateSchema(
        IObjectTypeDescriptor descriptor,
        SchemaDefinitionExtended schema,
        InputObjectType inputType,
        EntityFilterInputType filterInputType,
        ReferenceTargets? references = null,
        AccessLookupTargets? lookupTargets = null)
    {
        var schemaName = schema.GetSchemaNameForProject();
        var fieldName = $"update{schemaName}";

        descriptor.Field(fieldName)
            .UseEditSchemaAccess(schema)
            .Argument(GraphQlConstant.FilterFieldName, a => a.Type<StringType>().Description("Use where instead"))
            .Argument(GraphQlConstant.WhereFieldName, a => a.Type(filterInputType).Description("Filter the results by a MongoDB filter document."))
            .Argument(GraphQlConstant.InputFieldName, a => a.Type(inputType).Description("The input data to update."))
            .Type<ObjectType<ActionResponse>>()
            .Resolve(async ctx => lookupTargets is null
                ? await _mutationService.UpdateAsync(schema, ctx, inputType, references)
                : await _mutationService.UpdateAsync(schema, ctx, inputType, references, lookupTargets));
    }

    public void ResolveDeleteSchema(
        IObjectTypeDescriptor descriptor,
        SchemaDefinitionExtended schema,
        InputObjectType inputType,
        EntityFilterInputType filterInputType,
        AccessLookupTargets? lookupTargets = null)
    {
        var schemaName = schema.GetSchemaNameForProject();
        var fieldName = $"delete{schemaName}";

        descriptor.Field(fieldName)
            .UseDeleteSchemaAccess(schema)
            .Argument(GraphQlConstant.FilterFieldName, a => a.Type<StringType>().Description("Use where instead"))
            .Argument(GraphQlConstant.WhereFieldName, a => a.Type(filterInputType).Description("Filter the results by a MongoDB filter document."))
            .Argument(GraphQlConstant.InputFieldName, a => a.Type(inputType).Description("The input data to delete."))
            .Description($"Delete {schemaName} items.")
            .Type<ObjectType<ActionResponse>>()
            .Resolve(async ctx => lookupTargets is null
                ? await _mutationService.DeleteAsync(schema, ctx, inputType)
                : await _mutationService.DeleteAsync(schema, ctx, inputType, lookupTargets));
    }

    public void ResolveBulkDeleteSchema(
        IObjectTypeDescriptor descriptor,
        SchemaDefinitionExtended schema,
        InputObjectType inputType,
        EntityFilterInputType filterInputType,
        AccessLookupTargets? lookupTargets = null)
    {
        var schemaName = schema.GetSchemaNameForProject();
        var fieldName = $"deleteMany{schemaName}";

        descriptor.Field(fieldName)
            .UseDeleteSchemaAccess(schema)
            .Argument(GraphQlConstant.FilterFieldName, a => a.Type<StringType>().Description("Use where instead"))
            .Argument(GraphQlConstant.WhereFieldName, a => a.Type(filterInputType).Description("Filter the results by a MongoDB filter document."))
            .Argument(GraphQlConstant.InputFieldName, a => a.Type(inputType).Description("The input data to delete."))
            .Description($"Delete {schemaName} items.")
            .Type<ObjectType<ActionResponse>>()
            .Resolve(async ctx => lookupTargets is null
                ? await _mutationService.BulkDeleteAsync(schema, ctx, inputType)
                : await _mutationService.BulkDeleteAsync(schema, ctx, inputType, lookupTargets));
    }

    public void ResolveBulkInsertSchema(
        IObjectTypeDescriptor descriptor,
        SchemaDefinitionExtended schema,
        InputObjectType inputType,
        ReferenceTargets? references = null,
        AccessLookupTargets? lookupTargets = null)
    {
        var schemaName = schema.GetSchemaNameForProject();
        var fieldName = $"insertMany{schemaName}";

        descriptor.Field(fieldName)
            .UseWriteSchemaAccess(schema)
            .Argument(GraphQlConstant.InputFieldName, a => a.Type(new ListTypeNode(new NamedTypeNode($"{schemaName}InsertInput"))).Description("The input data to bulk insert."))
            .Description($"Bulk insert {schemaName} items.")
            .Type<ObjectType<BulkActionResponse>>()
            .Resolve(async ctx => lookupTargets is null
                ? await _mutationService.BulkInsertAsync(schema, ctx, inputType, references)
                : await _mutationService.BulkInsertAsync(schema, ctx, inputType, references, lookupTargets));
    }

    public void ResolveBulkUpdateSchema(
        IObjectTypeDescriptor descriptor,
        SchemaDefinitionExtended schema,
        InputObjectType inputType,
        EntityFilterInputType filterInputType,
        ReferenceTargets? references = null,
        AccessLookupTargets? lookupTargets = null)
    {
        var schemaName = schema.GetSchemaNameForProject();
        var fieldName = $"updateMany{schemaName}";

        descriptor.Field(fieldName)
            .UseEditSchemaAccess(schema)
            .Argument(GraphQlConstant.FilterFieldName, a => a.Type<StringType>().Description("Use where instead"))
            .Argument(GraphQlConstant.WhereFieldName, a => a.Type(filterInputType).Description("Filter the results by a MongoDB filter document."))
            .Argument(GraphQlConstant.InputFieldName, a => a.Type(inputType).Description("The input data to bulk update."))
            .Description($"Bulk update {schemaName} items matching the filter.")
            .Type<ObjectType<ActionResponse>>()
            .Resolve(async ctx => lookupTargets is null
                ? await _mutationService.BulkUpdateAsync(schema, ctx, inputType, references)
                : await _mutationService.BulkUpdateAsync(schema, ctx, inputType, references, lookupTargets));
    }
}