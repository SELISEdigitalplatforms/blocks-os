using Blocks.Genesis;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models.Constants;
using Microsoft.Extensions.Logging;

namespace DataGateway.DomainService.GraphQL;

/// <summary>
/// Turns the transport-neutral <see cref="GatewayException"/> into the GraphQL error the gateway has
/// always returned, so shared code can throw one exception type and GraphQL callers see no change.
/// An access rule that couldn't be checked (<see cref="AccessCheckFailedException"/>) becomes a
/// <see cref="GraphQlConstant.AccessCheckFailedErrorCode"/> error whose message names the schema only.
/// </summary>
public static class GatewayExceptionTranslation
{
    public static GraphQLException ToGraphQLException(this GatewayException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        var error = ErrorBuilder.New()
            .SetMessage(ex.Message)
            .SetCode(ex.Code);

        if (ex.FieldErrors is not null)
        {
            error.SetExtension(
                "validationErrors",
                ex.FieldErrors
                    .Select(e => new { field = e.Field, message = e.Message, validationType = e.ValidationType })
                    .ToArray());
        }

        return new GraphQLException(error.Build());
    }

    /// <summary>The GraphQL error of an access rule that couldn't be checked: its message (the schema only) and code.</summary>
    public static GraphQLException ToGraphQLException(this AccessCheckFailedException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        return new GraphQLException(ErrorBuilder.New()
            .SetMessage(ex.Message)
            .SetCode(GraphQlConstant.AccessCheckFailedErrorCode)
            .Build());
    }

    public static async Task<T> TranslateAsync<T>(Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        try
        {
            return await action();
        }
        catch (GatewayException ex)
        {
            throw ex.ToGraphQLException();
        }
    }

    /// <summary>
    /// As <see cref="TranslateAsync{T}(Func{Task{T}})"/>, and an <see cref="AccessCheckFailedException"/> is refused
    /// naming <paramref name="schemaName"/> (the evaluators throw it without one), its reason logged here only.
    /// </summary>
    public static async Task<T> TranslateAsync<T>(Func<Task<T>> action, string schemaName, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(logger);

        try
        {
            return await action();
        }
        catch (GatewayException ex)
        {
            throw ex.ToGraphQLException();
        }
        catch (AccessCheckFailedException ex)
        {
            var named = string.IsNullOrEmpty(ex.SchemaName) ? new AccessCheckFailedException(schemaName, ex.Reason, ex) : ex;
            logger.LogWarning(named, "GraphQL request refused: an access rule of {SchemaName} couldn't be checked: {Reason}", named.SchemaName, named.Reason);
            throw named.ToGraphQLException();
        }
    }
}
