namespace Functions.DomainService.TenantApp
{
    /// <summary>
    /// A refusal of the Tenant Function App with its HTTP status and a stable code. The message is safe to show:
    /// it never holds a secret value, a token or another tenant's data.
    /// </summary>
    public class FunctionAppException(int statusCode, string code, string message) : Exception(message)
    {
        public int StatusCode { get; } = statusCode;
        public string Code { get; } = code;

        public static FunctionAppException Unauthorized() => new(401, FunctionAppCodes.Unauthorized, "Token missing, invalid or expired.");
        public static FunctionAppException BadRequest(string message) => new(400, FunctionAppCodes.BadRequest, message);
        public static FunctionAppException NotFound(string message) => new(404, FunctionAppCodes.NotFound, message);
        public static FunctionAppException Conflict(string message) => new(409, FunctionAppCodes.Conflict, message);
        public static FunctionAppException Unavailable(string message) => new(503, FunctionAppCodes.Unavailable, message);
        public static FunctionAppException RateLimited() => new(429, FunctionAppCodes.RateLimited, "Too many calls; try again shortly.");
        public static FunctionAppException NotPods() => new(409, FunctionAppCodes.NotPods, "This project does not run on the function app (runtime is not pods).");
    }

    /// <summary>Error codes of the Tenant Function App answers.</summary>
    public static class FunctionAppCodes
    {
        public const string Unauthorized = "FN_UNAUTHORIZED";
        public const string BadRequest = "FN_BAD_REQUEST";
        public const string NotFound = "FN_NOT_FOUND";
        public const string Conflict = "FN_CONFLICT";
        public const string MergeConflict = "FN_MERGE_CONFLICT";
        public const string Unavailable = "FN_UNAVAILABLE";
        public const string RateLimited = "FN_RATE_LIMITED";
        public const string NotPods = "FN_NOT_PODS";
        public const string TooLarge = "FN_TOO_LARGE";
        public const string ServiceError = "FN_SERVICE_ERROR";
        public const string RegistryError = "FN_REGISTRY_ERROR";
    }
}
