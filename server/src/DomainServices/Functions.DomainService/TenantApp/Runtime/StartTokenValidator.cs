using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>The signing keys of the tenant cluster's service account tokens.</summary>
    public interface IClusterKeySource
    {
        /// <summary>The keys; <paramref name="refresh"/> reloads them (an unknown key id after a key rotation).</summary>
        Task<IReadOnlyList<SecurityKey>> GetKeysAsync(bool refresh, CancellationToken cancellationToken = default);
    }

    /// <summary>Checks a pod's start token (projected service account token) and returns its namespace.</summary>
    public interface IStartTokenValidator
    {
        /// <summary>The token's namespace, or null when the token is not valid (signature, issuer, audience, lifetime, service account).</summary>
        Task<string?> ValidateAsync(string token, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IClusterKeySource"/>
    /// <remarks>JWKS from <c>ClusterJwksUrl</c> or the issuer's discovery document; cached 10 minutes, a forced reload at most once a minute.</remarks>
    public sealed class ClusterKeySource : IClusterKeySource
    {
        public const string HttpClientName = "FunctionAppCluster";
        private static readonly TimeSpan CacheLife = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan MinRefreshGap = TimeSpan.FromMinutes(1);

        private readonly IHttpClientFactory _http;
        private readonly FunctionAppOptions.RuntimeOptions _options;
        private readonly TimeProvider _clock;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private IReadOnlyList<SecurityKey> _keys = [];
        private DateTimeOffset _loadedAt = DateTimeOffset.MinValue;

        public ClusterKeySource(IHttpClientFactory http, IOptions<FunctionAppOptions> options, TimeProvider? clock = null)
        {
            _http = http;
            _options = options.Value.Runtime;
            _clock = clock ?? TimeProvider.System;
        }

        public async Task<IReadOnlyList<SecurityKey>> GetKeysAsync(bool refresh, CancellationToken cancellationToken = default)
        {
            var now = _clock.GetUtcNow();
            if (!NeedsLoad(refresh, now)) return _keys;

            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (!NeedsLoad(refresh, now)) return _keys;
                var client = _http.CreateClient(HttpClientName);
                var jwksUrl = string.IsNullOrWhiteSpace(_options.ClusterJwksUrl)
                    ? await DiscoverJwksUrlAsync(client, cancellationToken)
                    : _options.ClusterJwksUrl;
                var json = await client.GetStringAsync(new Uri(jwksUrl), cancellationToken);
                _keys = [.. new JsonWebKeySet(json).GetSigningKeys()];
                _loadedAt = now;
                return _keys;
            }
            finally
            {
                _gate.Release();
            }
        }

        private bool NeedsLoad(bool refresh, DateTimeOffset now)
            => _keys.Count == 0 || now - _loadedAt > CacheLife || (refresh && now - _loadedAt > MinRefreshGap);

        private async Task<string> DiscoverJwksUrlAsync(HttpClient client, CancellationToken cancellationToken)
        {
            var discovery = new Uri(_options.ClusterIssuer.TrimEnd('/') + "/.well-known/openid-configuration");
            using var document = JsonDocument.Parse(await client.GetStringAsync(discovery, cancellationToken));
            return document.RootElement.TryGetProperty("jwks_uri", out var uri) && uri.GetString() is { Length: > 0 } value
                ? value
                : throw new InvalidOperationException("The cluster discovery document has no jwks_uri.");
        }
    }

    /// <inheritdoc cref="IStartTokenValidator"/>
    public sealed class StartTokenValidator : IStartTokenValidator
    {
        private const string SubjectPrefix = "system:serviceaccount:";
        private static readonly string[] Algorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSha384, SecurityAlgorithms.RsaSha512, SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.EcdsaSha384];

        private readonly IClusterKeySource _keys;
        private readonly FunctionAppOptions.RuntimeOptions _options;
        private readonly ILogger<StartTokenValidator> _logger;
        private static readonly JsonWebTokenHandler Handler = new();

        public StartTokenValidator(IClusterKeySource keys, IOptions<FunctionAppOptions> options, ILogger<StartTokenValidator> logger)
        {
            _keys = keys;
            _options = options.Value.Runtime;
            _logger = logger;
        }

        public async Task<string?> ValidateAsync(string token, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_options.ClusterIssuer))
                throw FunctionAppException.Unavailable("Function app bootstrap is not configured.");
            if (string.IsNullOrWhiteSpace(token) || token.Length > 16 * 1024) return null;

            var result = await ValidateWithKeysAsync(token, refresh: false, cancellationToken);
            if (result.Exception is SecurityTokenSignatureKeyNotFoundException)
                result = await ValidateWithKeysAsync(token, refresh: true, cancellationToken);

            if (!result.IsValid)
            {
                _logger.LogWarning("A function app start token was refused: {Reason}", result.Exception?.GetType().Name);
                return null;
            }

            return NamespaceOf(result.SecurityToken as JsonWebToken);
        }

        private async Task<TokenValidationResult> ValidateWithKeysAsync(string token, bool refresh, CancellationToken cancellationToken)
        {
            var parameters = new TokenValidationParameters
            {
                ValidIssuer = _options.ClusterIssuer,
                ValidAudience = _options.Audience,
                IssuerSigningKeys = await _keys.GetKeysAsync(refresh, cancellationToken),
                ValidAlgorithms = Algorithms,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
            };
            return await Handler.ValidateTokenAsync(token, parameters);
        }

        /// <summary>The namespace of <c>system:serviceaccount:&lt;namespace&gt;:&lt;name&gt;</c> when the name is the pods' service account.</summary>
        private string? NamespaceOf(JsonWebToken? token)
        {
            var subject = token?.Subject;
            if (subject is null || !subject.StartsWith(SubjectPrefix, StringComparison.Ordinal)) return null;
            var parts = subject[SubjectPrefix.Length..].Split(':');
            if (parts.Length != 2 || parts[0].Length == 0) return null;
            if (!string.IsNullOrEmpty(_options.ServiceAccountName) && !string.Equals(parts[1], _options.ServiceAccountName, StringComparison.Ordinal))
                return null;
            return parts[0];
        }
    }
}
