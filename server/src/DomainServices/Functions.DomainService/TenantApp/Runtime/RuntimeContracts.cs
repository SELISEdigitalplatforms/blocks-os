using System.Text.Json.Serialization;

namespace Functions.DomainService.TenantApp.Runtime
{
    // Shapes of blocks-functions packages/contracts/openapi/os-runtime.yaml. Optional fields are left out when null.

    public sealed class BootstrapResponse
    {
        [JsonPropertyName("sessionToken")] public string SessionToken { get; init; } = string.Empty;
        [JsonPropertyName("expiresAt")] public DateTimeOffset ExpiresAt { get; init; }
        [JsonPropertyName("tenant")] public TenantInfo Tenant { get; init; } = new();
        [JsonPropertyName("config")] public IReadOnlyDictionary<string, string> Config { get; init; } = new Dictionary<string, string>();
        [JsonPropertyName("redis")] public RedisLogin Redis { get; init; } = new();

        [JsonPropertyName("mongo"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public MongoLogin? Mongo { get; init; }

        [JsonPropertyName("blocks"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public BlocksApiConfig? Blocks { get; init; }

        [JsonPropertyName("auth"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public BootstrapAuth? Auth { get; init; }
    }

    /// <summary>Cookie sign-in of browser callers (os-runtime.yaml BootstrapAuth).</summary>
    public sealed class BootstrapAuth
    {
        /// <summary>Cookie that holds the tenant's third-party JWT (Genesis ThirdPartyJwtTokenParameters.CookieKey).</summary>
        [JsonPropertyName("thirdPartyCookieKey"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ThirdPartyCookieKey { get; init; }

        /// <summary>The tenant's application domains (hosts or URLs); "*" is never sent.</summary>
        [JsonPropertyName("allowedOrigins"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? AllowedOrigins { get; init; }
    }

    public sealed class TenantInfo
    {
        [JsonPropertyName("tenantId")] public string TenantId { get; init; } = string.Empty;
        [JsonPropertyName("version")] public long Version { get; init; }
        [JsonPropertyName("isDisabled")] public bool IsDisabled { get; init; }
        [JsonPropertyName("environment")] public string Environment { get; init; } = string.Empty;
        [JsonPropertyName("allowedOrigins")] public IReadOnlyList<string> AllowedOrigins { get; init; } = [];
        [JsonPropertyName("jwt")] public TenantJwt Jwt { get; init; } = new();

        /// <summary>The root tenant's key: root impersonation tokens for this tenant are accepted too. Left out when unknown.</summary>
        [JsonPropertyName("rootJwt"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RootJwt? RootJwt { get; init; }

        [JsonPropertyName("pausedFunctions")] public IReadOnlyList<string> PausedFunctions { get; init; } = [];

        /// <summary>Off: the pods refuse WebSocket connections and close open ones. Always sent (the pods read an absent value as on).</summary>
        [JsonPropertyName("websocketsEnabled")] public bool WebSocketsEnabled { get; init; } = true;
    }

    /// <summary>The root tenant's token key (os-runtime.yaml RootJwt): issuer, audiences, public key and the root tenant id.</summary>
    public sealed class RootJwt
    {
        [JsonPropertyName("tenantId")] public string TenantId { get; init; } = string.Empty;
        [JsonPropertyName("issuer")] public string Issuer { get; init; } = string.Empty;
        [JsonPropertyName("audiences")] public IReadOnlyList<string> Audiences { get; init; } = [];
        [JsonPropertyName("publicKeyPem")] public string PublicKeyPem { get; init; } = string.Empty;
    }

    /// <summary>
    /// A tenant's runtime snapshot for the blocks-functions service (Redis door): the bootstrap without logins and
    /// session, plus the secret names the tenant allowed for its functions. The service adds the logins itself.
    /// </summary>
    public sealed class TenantSnapshot
    {
        [JsonPropertyName("tenant")] public TenantInfo Tenant { get; init; } = new();
        [JsonPropertyName("config")] public IReadOnlyDictionary<string, string> Config { get; init; } = new Dictionary<string, string>();

        [JsonPropertyName("blocks"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public BlocksApiConfig? Blocks { get; init; }

        [JsonPropertyName("auth"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public BootstrapAuth? Auth { get; init; }

        [JsonPropertyName("secretNames")] public IReadOnlyList<string> SecretNames { get; init; } = [];
    }

    public sealed class TenantJwt
    {
        [JsonPropertyName("issuer")] public string Issuer { get; init; } = string.Empty;
        [JsonPropertyName("audiences")] public IReadOnlyList<string> Audiences { get; init; } = [];
        [JsonPropertyName("publicKeyPem")] public string PublicKeyPem { get; init; } = string.Empty;
    }

    public sealed class RedisLogin
    {
        [JsonPropertyName("url")] public string Url { get; init; } = string.Empty;
        [JsonPropertyName("username")] public string Username { get; init; } = string.Empty;
        [JsonPropertyName("password")] public string Password { get; init; } = string.Empty;
        [JsonPropertyName("keyPrefix")] public string KeyPrefix { get; init; } = string.Empty;
    }

    public sealed class MongoLogin
    {
        [JsonPropertyName("url")] public string Url { get; init; } = string.Empty;
        [JsonPropertyName("username")] public string Username { get; init; } = string.Empty;
        [JsonPropertyName("password")] public string Password { get; init; } = string.Empty;
        [JsonPropertyName("database")] public string Database { get; init; } = string.Empty;
    }

    /// <summary>The project's Blocks API for <c>ctx.blocks</c> (a ready @seliseblocks/client with this base URL).</summary>
    public sealed class BlocksApiConfig
    {
        [JsonPropertyName("baseUrl")] public string BaseUrl { get; init; } = string.Empty;
    }

    public sealed class SessionRefreshResponse
    {
        [JsonPropertyName("sessionToken")] public string SessionToken { get; init; } = string.Empty;
        [JsonPropertyName("expiresAt")] public DateTimeOffset ExpiresAt { get; init; }
    }

    public sealed class SecretResponse
    {
        [JsonPropertyName("value")] public string Value { get; init; } = string.Empty;
    }

    /// <summary>Body of the service's snapshot call.</summary>
    public sealed class TenantSnapshotRequest
    {
        [JsonPropertyName("tenantId")] public string? TenantId { get; init; }
    }

    /// <summary>Body of the service's monitor forward: the tenant (from its request stream) and the pod's batch.</summary>
    public sealed class TenantMonitorForward
    {
        [JsonPropertyName("tenantId")] public string? TenantId { get; init; }
        [JsonPropertyName("batch")] public Monitor.TenantMonitorBatch? Batch { get; init; }
    }

    /// <summary>Error body of every non-2xx runtime answer.</summary>
    public sealed record RuntimeErrorBody(
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("message")] string Message);
}
