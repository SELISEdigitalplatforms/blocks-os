using Blocks.Genesis.DataAccess.Evaluation;
using System;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models;
using HotChocolate.Resolvers;

namespace DataGateway.DomainService.Middlewares;

public class DeleteSchemaAccessMiddleware
{

    private readonly FieldDelegate _next;
    private readonly SchemaDefinitionExtended _schema;

    public DeleteSchemaAccessMiddleware(FieldDelegate next, SchemaDefinitionExtended schema)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _schema = schema ?? throw new ArgumentNullException(nameof(schema));
    }

    public Task InvokeAsync(IMiddlewareContext context)
    {
        return SchemaAccessMiddlewareHelper.InvokeAsync(
            context,
            _next,
            _schema.DeleteAccessLevel,
            nameof(DeleteSchemaAccessMiddleware),
            _schema.SchemaName,
            SchemaAccessIntent.Write);
    }

}


