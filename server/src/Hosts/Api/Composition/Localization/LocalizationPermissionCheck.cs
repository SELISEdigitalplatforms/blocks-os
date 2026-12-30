using Microsoft.AspNetCore.Authorization;

namespace Api.Composition.Localization;

/// <summary>
/// A localization permission checked in code, for an action that cannot carry <c>[ProtectedEndPoint]</c> because
/// another check must come first (spec #375 §6.3: the model-selection flag answers 404 before the permission). The
/// permission is resolved by Genesis's own <c>Protected</c> policy, the one behind every <c>[ProtectedEndPoint]</c>,
/// as <c>NotifierSendPermission</c> does: the resource goes in through the <c>HttpContext.Items</c> key that policy reads.
/// </summary>
public static class LocalizationPermissionCheck
{
    /// <summary>Genesis's permission policy (<c>ProtectedEndPointAttribute.Policy</c>).</summary>
    public const string ProtectedPolicy = "Protected";

    /// <summary>The <c>HttpContext.Items</c> key the Genesis permission handler reads the resource from.</summary>
    public const string ResourceItemKey = "ProtectedResourceName";

    /// <summary>
    /// Whether the caller of <paramref name="httpContext"/> holds <paramref name="resource"/>. A failed lookup counts as
    /// no permission (never a 500) and logs one warning with the exception type only; that includes a cancellation that is
    /// not the caller's abort, such as a timeout inside the lookup.
    /// </summary>
    public static async Task<bool> IsPermittedAsync(IAuthorizationService authorization, HttpContext httpContext,
        string resource, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(logger);

        string failureType;
        httpContext.Items[ResourceItemKey] = resource;
        try
        {
            var result = await authorization.AuthorizeAsync(httpContext.User, httpContext, ProtectedPolicy);
            return result.Succeeded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !httpContext.RequestAborted.IsCancellationRequested)
        {
            failureType = ex.GetType().Name;
        }
        finally
        {
            httpContext.Items.Remove(ResourceItemKey);
        }

        // Logged outside the catch with the type only: a lookup message may name hosts or records.
        logger.LogWarning("Localization permission check for {Resource} failed ({ExceptionType}); treated as without permission",
            resource, failureType);
        return false;
    }
}
