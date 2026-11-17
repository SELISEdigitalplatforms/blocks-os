using Microsoft.AspNetCore.Http;

namespace Api.Controllers.Os;

/// <summary>Gets the caller address after trusted forwarded-header processing has run.</summary>
public static class IntegrationClientIp
{
    public static string Resolve(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
