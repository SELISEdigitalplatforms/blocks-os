using System.Diagnostics;
using Blocks.Genesis;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using HotChocolate.Resolvers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Middlewares;

internal static class SchemaAccessMiddlewareHelper
{
    public static async Task InvokeAsync(
        IMiddlewareContext context,
        FieldDelegate next,
        SchemaAccessLevel accessLevel,
        string middlewareName,
        string entityName,
        SchemaAccessIntent intent)
    {
        // Runs before QueryService/MutationService ever gets invoked, so this is the only chance
        // to record what a request was for when access is denied here (tenant/auth checks below)
        // — those services never get a chance to set it themselves. CollectionName/MongoQuery
        // are left for QueryService/MutationService to set once execution actually reaches the
        // point of building a Mongo query.
        var gatewayOperation = GatewayOperationActivity.GetOrCreate(Activity.Current);
        gatewayOperation.SchemaName = context.Selection.Field.Name;
        gatewayOperation.EntityName = entityName;

        // Debug only: nothing about the caller (no key, no token) is written, and not on the default level.
        var logger = context.Services.GetService<ILoggerFactory>()?.CreateLogger("DataGateway.SchemaAccess");
        logger?.LogDebug("{Middleware}: accessLevel {AccessLevel}", middlewareName, accessLevel);
        var httpContextAccessor = context.Services.GetService<IHttpContextAccessor>();
        var httpContext = httpContextAccessor?.HttpContext;
        var decision = SchemaAccessGate.Check(httpContext, accessLevel, intent);
        if (decision == SchemaAccessDecision.InvalidTenant)
        {
            logger?.LogDebug("{Middleware}: tenant is not valid", middlewareName);
            throw Rejected(GatewayFailureKind.Authentication, "Tenant is not valid.");
        }

        if (decision == SchemaAccessDecision.FeatureDenied)
        {
            logger?.LogDebug("{Middleware}: the environment member lacks the Data Gateway action", middlewareName);
            throw Rejected(GatewayFailureKind.Authorization, SchemaAccessGate.FeatureAccessDenied, GraphQlConstant.ForbiddenErrorCode);
        }

        if (accessLevel == SchemaAccessLevel.Public)
        {
            await next(context);
            return;
        }

        var isAuthenticated = decision == SchemaAccessDecision.Allowed;
        logger?.LogDebug("{Middleware}: isAuthenticated {IsAuthenticated}", middlewareName, isAuthenticated);

        if (decision == SchemaAccessDecision.NotAuthenticated)
        {
            logger?.LogDebug("{Middleware}: user is not authenticated", middlewareName);
            throw Rejected(GatewayFailureKind.Authentication, "User is not authenticated.");
        }

        await next(context);
    }

    /// <summary>
    /// Builds the GraphQL error for a rejected request and records why on the request log, so the
    /// log distinguishes "we don't know who you are" from the other ways a request can fail.
    /// </summary>
    private static GraphQLException Rejected(string failureKind, string message, string code = GraphQlConstant.UnauthorizedErrorCode)
    {
        GatewayOperationActivity.MarkFailed(
            Activity.Current, failureKind, message, code);

        return new GraphQLException(
            ErrorBuilder.New()
                .SetMessage(message)
                .SetCode(code)
                .Build());
    }
}
