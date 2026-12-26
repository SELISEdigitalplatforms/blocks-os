using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DataGateway.DomainService.Gateway;

public enum SchemaAccessDecision
{
    Allowed,
    InvalidTenant,
    NotAuthenticated,

    /// <summary>
    /// The environment member lacks the Data Gateway action the call needs (<c>Enforce</c> mode only). Each transport
    /// refuses it with <see cref="GraphQlConstant.ForbiddenErrorCode"/> and <see cref="SchemaAccessGate.FeatureAccessDenied"/>.
    /// </summary>
    FeatureDenied
}

/// <summary>Whether a schema call reads records or writes (inserts, edits or deletes) them.</summary>
public enum SchemaAccessIntent
{
    Read,
    Write
}

/// <summary>
/// The tenant and authentication check every schema field goes through before it runs. It only
/// decides; each transport turns a refusal into its own error.
/// </summary>
public static class SchemaAccessGate
{
    /// <summary>The environment grant a member needs to read records.</summary>
    public const string ReadRecordsOperation = "data-gateway::read-records";

    /// <summary>The environment grant a member needs to insert, edit or delete records.</summary>
    public const string ChangeRecordsOperation = "data-gateway::change-records";

    /// <summary>The message of a <see cref="SchemaAccessDecision.FeatureDenied"/> refusal, as Genesis's member access check words it.</summary>
    public const string FeatureAccessDenied = "Feature_Access_Denied";

    private const string AuditedKeyPrefix = "blocks-data::member-access-audited::";

    public static SchemaAccessDecision Check(HttpContext? httpContext, SchemaAccessLevel accessLevel, SchemaAccessIntent intent)
    {
        if (!IsValidTenant(httpContext))
            return SchemaAccessDecision.InvalidTenant;

        // Before the public shortcut: an environment member needs the action even on a schema open to everyone.
        if (!HasFeatureAccess(httpContext, intent))
            return SchemaAccessDecision.FeatureDenied;

        if (accessLevel == SchemaAccessLevel.Public)
            return SchemaAccessDecision.Allowed;

        return IsAuthenticated(httpContext)
            ? SchemaAccessDecision.Allowed
            : SchemaAccessDecision.NotAuthenticated;
    }

    /// <summary>
    /// The Data Gateway action check for a request Genesis's member access check found a member access on (an
    /// environment session while the check is <c>Audit</c> or <c>Enforce</c>). It uses that single read and reads
    /// nothing itself. A request without one (mode <c>Off</c>, a project's own token, an anonymous caller) is decided
    /// exactly as before. <c>Audit</c> logs one warning per request and action and lets the call through.
    /// </summary>
    private static bool HasFeatureAccess(HttpContext? httpContext, SchemaAccessIntent intent)
    {
        var access = httpContext?.GetMemberAccess();
        if (access is null)
            return true;

        var operation = intent == SchemaAccessIntent.Write ? ChangeRecordsOperation : ReadRecordsOperation;
        if (access.Has(operation))
            return true;

        // A member access is only on the request while the check runs, so without settings it is enforced.
        var services = httpContext!.RequestServices;
        var enforce = (services?.GetService<MemberAccessSettings>()?.Mode ?? MemberAccessMode.Enforce) == MemberAccessMode.Enforce;
        LogOnce(httpContext, services, operation, enforce);
        return !enforce;
    }

    private static void LogOnce(HttpContext httpContext, IServiceProvider? services, string operation, bool enforce)
    {
        var key = AuditedKeyPrefix + operation;
        if (httpContext.Items.ContainsKey(key))
            return;
        httpContext.Items[key] = true;

        var context = BlocksContext.GetContext();
        services?.GetService<ILoggerFactory>()?.CreateLogger("DataGateway.SchemaAccess").LogWarning(
            "Data Gateway member access {Outcome}: {Endpoint} needs {Operation}; tenant {TenantId}, user {UserId}",
            enforce ? "Refused" : "Audited", httpContext.GetEndpoint()?.DisplayName, operation, context?.TenantId, context?.UserId);
    }

    private static bool IsValidTenant(HttpContext? httpContext)
    {
        // if x-blocks-key from header matches with constant tenantid or is a blocks cloud tenant then it's a valid tenant
        var blocksKey = httpContext?.Request.Headers[GraphQlConstant.BlocksKeyHeaderKey].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(blocksKey))
            return false;

        return blocksKey == TenantContext.GetTenantId() || RequestContextAccessor.Current.IsRequestFromBlocksCloud;
    }

    private static bool IsAuthenticated(HttpContext? httpContext)
    {
        if (httpContext is null)
            return false;

        var hasAuthorizationHeader = !string.IsNullOrWhiteSpace(httpContext.Request.Headers.Authorization);
        var hasAuthCookie = HasAuthCookie(httpContext);
        var isUserAuthenticated = httpContext.User?.Identity?.IsAuthenticated ?? false;

        return (hasAuthorizationHeader || hasAuthCookie) && isUserAuthenticated;
    }

    private static bool HasAuthCookie(HttpContext httpContext)
    {
        // Cookie key is always access_token_{x-blocks-key}
        var blocksKey = httpContext.Request.Headers[GraphQlConstant.BlocksKeyHeaderKey].FirstOrDefault();
        return !string.IsNullOrWhiteSpace(blocksKey);
    }
}
