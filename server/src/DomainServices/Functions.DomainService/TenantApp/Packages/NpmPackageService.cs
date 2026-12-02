using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Functions.DomainService.TenantApp.Packages
{
    public sealed record NpmPackageHit(string Name, string Version, string? Description, string? License, long? WeeklyDownloads, long? MonthlyDownloads);

    public sealed record NpmPackageVersions(string Name, string? Latest, IReadOnlyList<string> Versions);

    /// <summary>The npm registry as the editor's package list needs it.</summary>
    public interface INpmRegistryClient
    {
        Task<string> GetAsync(string relativeUrl, bool abbreviated, CancellationToken cancellationToken = default);
    }

    /// <summary>Package search and version list with a short cache. A registry that is down or slow answers 503.</summary>
    public interface INpmPackageService
    {
        Task<IReadOnlyList<NpmPackageHit>> SearchAsync(string text, int size, CancellationToken cancellationToken = default);
        Task<NpmPackageVersions> GetVersionsAsync(string name, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="INpmRegistryClient"/>
    public sealed class NpmRegistryClient : INpmRegistryClient
    {
        public const string HttpClientName = "FunctionAppNpm";
        private readonly IHttpClientFactory _http;
        private readonly FunctionAppOptions.NpmOptions _options;

        public NpmRegistryClient(IHttpClientFactory http, IOptions<FunctionAppOptions> options)
        {
            _http = http;
            _options = options.Value.Npm;
        }

        public async Task<string> GetAsync(string relativeUrl, bool abbreviated, CancellationToken cancellationToken = default)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 30)));
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(_options.RegistryUrl), relativeUrl));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(abbreviated ? "application/vnd.npm.install-v1+json" : "application/json"));
            using var response = await _http.CreateClient(HttpClientName).SendAsync(request, timeout.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) throw FunctionAppException.NotFound("No such package.");
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(timeout.Token);
        }
    }

    /// <inheritdoc cref="INpmPackageService"/>
    public sealed partial class NpmPackageService : INpmPackageService
    {
        private const int MaxCacheEntries = 2000;
        private readonly INpmRegistryClient _client;
        private readonly FunctionAppOptions.NpmOptions _options;
        private readonly ILogger<NpmPackageService> _logger;
        private readonly TimeProvider _clock;
        private readonly ConcurrentDictionary<string, (object Value, DateTimeOffset Until)> _cache = new(StringComparer.Ordinal);

        public NpmPackageService(INpmRegistryClient client, IOptions<FunctionAppOptions> options, ILogger<NpmPackageService> logger, TimeProvider? clock = null)
        {
            _client = client;
            _options = options.Value.Npm;
            _logger = logger;
            _clock = clock ?? TimeProvider.System;
        }

        /// <summary>npm package names (scoped or not, max 214, lower case).</summary>
        [GeneratedRegex("^(@[a-z0-9-~][a-z0-9-._~]*/)?[a-z0-9-~][a-z0-9-._~]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex NamePattern();

        public static bool IsValidName(string? name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 214) return false;
            try
            {
                return NamePattern().IsMatch(name);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        public Task<IReadOnlyList<NpmPackageHit>> SearchAsync(string text, int size, CancellationToken cancellationToken = default)
        {
            text = (text ?? string.Empty).Trim();
            if (text.Length is 0 or > 100) throw FunctionAppException.BadRequest("Search text is 1 to 100 characters.");
            size = Math.Clamp(size <= 0 ? 20 : size, 1, 50);
            var url = $"-/v1/search?text={Uri.EscapeDataString(text)}&size={size}";
            return CachedAsync("s:" + url, async () => ParseSearch(await CallAsync(url, abbreviated: false, cancellationToken)));
        }

        public Task<NpmPackageVersions> GetVersionsAsync(string name, CancellationToken cancellationToken = default)
        {
            if (!IsValidName(name)) throw FunctionAppException.BadRequest("Not a valid npm package name.");
            var url = name.Replace("/", "%2f", StringComparison.Ordinal);
            return CachedAsync("v:" + name, async () => ParseVersions(name, await CallAsync(url, abbreviated: true, cancellationToken)));
        }

        private async Task<string> CallAsync(string url, bool abbreviated, CancellationToken cancellationToken)
        {
            try
            {
                return await _client.GetAsync(url, abbreviated, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "The npm registry did not answer");
                throw new FunctionAppException(503, FunctionAppCodes.RegistryError, "The npm registry cannot be reached; try again shortly.");
            }
        }

        private async Task<T> CachedAsync<T>(string key, Func<Task<T>> load) where T : class
        {
            var now = _clock.GetUtcNow();
            if (_cache.TryGetValue(key, out var hit) && hit.Until > now) return (T)hit.Value;
            var value = await load();
            if (_cache.Count >= MaxCacheEntries) _cache.Clear();
            _cache[key] = (value, now + TimeSpan.FromMinutes(Math.Clamp(_options.CacheMinutes, 0, 60)));
            return value;
        }

        internal static IReadOnlyList<NpmPackageHit> ParseSearch(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                if (!document.RootElement.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Array) return [];
                return [.. objects.EnumerateArray().Where(o => o.TryGetProperty("package", out _)).Select(o =>
                {
                    var package = o.GetProperty("package");
                    var downloads = o.TryGetProperty("downloads", out var d) ? d : default;
                    return new NpmPackageHit(
                        Text(package, "name") ?? string.Empty, Text(package, "version") ?? string.Empty, Text(package, "description"),
                        Text(package, "license"), Number(downloads, "weekly"), Number(downloads, "monthly"));
                })];
            }
            catch (JsonException)
            {
                throw new FunctionAppException(503, FunctionAppCodes.RegistryError, "The npm registry answered something unexpected.");
            }
        }

        internal static NpmPackageVersions ParseVersions(string name, string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                var latest = root.TryGetProperty("dist-tags", out var tags) ? Text(tags, "latest") : null;
                var versions = root.TryGetProperty("versions", out var all) && all.ValueKind == JsonValueKind.Object
                    ? all.EnumerateObject().Select(v => v.Name).Reverse().Take(500).ToList()
                    : [];
                return new NpmPackageVersions(name, latest, versions);
            }
            catch (JsonException)
            {
                throw new FunctionAppException(503, FunctionAppCodes.RegistryError, "The npm registry answered something unexpected.");
            }
        }

        private static string? Text(JsonElement element, string property)
            => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static long? Number(JsonElement element, string property)
            => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.TryGetInt64(out var number) ? number : null;
    }
}
