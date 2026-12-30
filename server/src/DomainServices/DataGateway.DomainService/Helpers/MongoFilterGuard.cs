using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models.Constants;
using MongoDB.Bson;

namespace DataGateway.DomainService.Helpers;

/// <summary>
/// Refuses a client-supplied raw Mongo filter (the legacy <c>filter</c> argument) that would make the database run
/// JavaScript: the <c>$where</c>, <c>$function</c> and <c>$accumulator</c> operators, or a BSON JavaScript value, at
/// any depth (inside <c>$and</c>/<c>$or</c>/<c>$expr</c>, arrays, nested documents).
///
/// The legacy filter is a raw Mongo query by design, so ordinary operators (<c>$eq</c>, <c>$ne</c>, <c>$regex</c>,
/// <c>$or</c>, <c>$expr</c>, …) stay allowed: the row-level access filter is always ANDed on top, so they cannot widen
/// what a caller reads. Server-side JavaScript is different: it runs once per scanned document, so one anonymous
/// request on a public entity could hold the database CPU for seconds. The check runs on the parsed document, so a
/// key written with JSON escapes (<c>"$where"</c>) is caught too.
/// </summary>
public static class MongoFilterGuard
{
    public const string ErrorCode = "DATA_GATEWAY_FILTER_OPERATOR_NOT_ALLOWED";

    private static readonly HashSet<string> ForbiddenOperators = new(StringComparer.Ordinal)
    {
        "$where",
        "$function",
        "$accumulator",
    };

    // Nesting a valid filter can need is far below this; it only stops a crafted document from exhausting the stack.
    private const int MaxDepth = 100;

    /// <summary>Throws <see cref="GatewayException"/> when <paramref name="filter"/> would run JavaScript.</summary>
    public static BsonDocument EnsureSafe(BsonDocument filter, string argumentName = "filter")
    {
        ArgumentNullException.ThrowIfNull(filter);
        var offending = FindForbidden(filter, 0);
        if (offending is not null)
        {
            var message = $"Argument '{argumentName}' cannot use '{offending}': server-side JavaScript is not allowed in a filter.";
            GatewayOperationActivity.MarkFailed(
                System.Diagnostics.Activity.Current, GatewayFailureKind.Validation, message, ErrorCode);
            throw new GatewayException(ErrorCode, message);
        }

        return filter;
    }

    private static string? FindForbidden(BsonValue value, int depth)
    {
        if (depth > MaxDepth)
            return "nesting deeper than " + MaxDepth;

        switch (value)
        {
            case BsonJavaScript:
                return "a JavaScript value";

            case BsonDocument document:
                foreach (var element in document)
                {
                    if (ForbiddenOperators.Contains(element.Name))
                        return element.Name;
                    var inner = FindForbidden(element.Value, depth + 1);
                    if (inner is not null)
                        return inner;
                }
                return null;

            case BsonArray array:
                foreach (var item in array)
                {
                    var inner = FindForbidden(item, depth + 1);
                    if (inner is not null)
                        return inner;
                }
                return null;

            default:
                return null;
        }
    }
}
