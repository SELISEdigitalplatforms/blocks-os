using System.Buffers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Api.Composition.Discovery;

/// <summary>
/// <c>GET</c>/<c>HEAD /.well-known/blocks.json</c>: the public, anonymous description of this Blocks instance (API, IAM
/// and console hosts, root tenant, public client ids, versions) that the CLI reads to add an instance by its console URL.
/// <para>
/// A short-circuit endpoint (as monitor's database diagnostics): it runs at <c>UseRouting</c>, so Genesis's CORS,
/// tenant validation, authentication, rate limit and onboarding middleware never see it, and it is in no Swagger
/// document. The forwarded headers and the console security headers registered before <c>UseRouting</c> still apply.
/// </para>
/// </summary>
public static class InstanceDiscoveryEndpoint
{
    /// <summary>The document's path on the os host.</summary>
    public const string Path = "/.well-known/blocks.json";

    /// <summary>Maps <see cref="Path"/>; values come from <c>FrontendRuntime</c> (environment variable first).</summary>
    public static IEndpointConventionBuilder MapInstanceDiscovery(this IEndpointRouteBuilder endpoints) =>
        MapInstanceDiscovery(endpoints, Environment.GetEnvironmentVariable);

    /// <summary>As <see cref="MapInstanceDiscovery(IEndpointRouteBuilder)"/>, with the environment lookup given (tests).</summary>
    internal static IEndpointConventionBuilder MapInstanceDiscovery(this IEndpointRouteBuilder endpoints, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(environment);

        var configuration = endpoints.ServiceProvider.GetRequiredService<IConfiguration>();
        var logger = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(InstanceDiscoveryEndpoint));
        var handler = new InstanceDiscoveryHandler(() => InstanceDiscoverySettings.Read(configuration, environment), logger);

        return endpoints.MapMethods(Path, [HttpMethods.Get, HttpMethods.Head], handler.HandleAsync)
            .ShortCircuit()
            .ExcludeFromDescription();
    }
}

/// <summary>
/// Answers the discovery requests. The configuration part of the document is read on the first request and kept for
/// the life of the process (the configuration document itself is loaded once at startup); only the fields that fall
/// back to the request (<c>name</c>, <c>osBaseUrl</c>) are rendered per request.
/// </summary>
internal sealed class InstanceDiscoveryHandler(Func<InstanceDiscoverySettings> read, ILogger logger)
{
    internal const string OkCacheControl = "public, max-age=300";
    internal const string NoStoreCacheControl = "no-store";
    private const string JsonContentType = "application/json; charset=utf-8";

    private static readonly byte[] _serverErrorBody = """{"error":"server_error"}"""u8.ToArray();

    private InstanceDiscoverySettings? _settings;
    private int _missingLogged;

    public async Task HandleAsync(HttpContext context)
    {
        var response = context.Response;
        int status;
        string cacheControl;
        byte[] body;
        try
        {
            var settings = _settings ??= read();
            if (settings.Missing.Count > 0)
            {
                LogMissingOnce(settings.Missing);
                (status, cacheControl, body) = (StatusCodes.Status503ServiceUnavailable, NoStoreCacheControl, settings.NotConfiguredBody());
            }
            else
            {
                (status, cacheControl, body) = (StatusCodes.Status200OK, OkCacheControl, settings.DocumentFor(context.Request));
            }
        }
        catch (Exception exception)
        {
            LogFailure(exception);
            (status, cacheControl, body) = (StatusCodes.Status500InternalServerError, NoStoreCacheControl, _serverErrorBody);
        }

        response.StatusCode = status;
        response.ContentType = JsonContentType;
        response.ContentLength = body.Length;
        response.Headers.CacheControl = cacheControl;
        response.Headers.AccessControlAllowOrigin = "*";
        response.Headers.XContentTypeOptions = "nosniff";

        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await response.Body.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Logs the failure's type and stack only, never the exception object: its message could quote a configuration
    /// value (C7).
    /// </summary>
    private void LogFailure(Exception exception) =>
        logger.LogError(
            "Instance discovery document could not be built: {ExceptionType} {StackTrace}",
            exception.GetType().FullName,
            exception.StackTrace);

    private void LogMissingOnce(IReadOnlyList<string> missing)
    {
        if (Interlocked.Exchange(ref _missingLogged, 1) == 0)
        {
            // Field names only, never values.
            logger.LogWarning("Instance discovery is not configured; missing: {Missing}", string.Join(", ", missing));
        }
    }
}

/// <summary>
/// The allowlisted discovery values read from configuration (spec §6). Each <c>FrontendRuntime</c> key is read as
/// <see cref="Blocks.Hosting.Web.RuntimeConfigRewriter"/> reads it: the <c>FrontendRuntime__&lt;KEY&gt;</c> environment
/// variable first, then <c>FrontendRuntime:&lt;KEY&gt;</c>. Blank values and values still holding a <c>__KEY__</c>
/// placeholder count as unset; URLs must be absolute https (or <c>http://localhost</c>) and lose trailing slashes.
/// <c>BLOCKS_API_BASE_URL</c> is never read: on dev it is the os host, and in self-hosted installs a per-service URL.
/// </summary>
internal sealed partial class InstanceDiscoverySettings
{
    internal const string ServiceVersion = "v4";
    internal const string GatewayRouting = "gateway";
    internal const string OsHostRouting = "os-host";
    private const string OidcDiscoverySuffix = ".well-known/openid-configuration";

    private byte[]? _staticDocument;

    public string? Name { get; private init; }
    public string? PlatformVersion { get; private init; }
    public string? ApiBaseUrl { get; private init; }
    public string? ApiRouting { get; private init; }
    public string? IamBaseUrl { get; private init; }
    public string? OsBaseUrl { get; private init; }
    public string? RootTenantId { get; private init; }
    public string? CliClientId { get; private init; }
    public string? ConsoleClientId { get; private init; }
    public string? LocalizationClientId { get; private init; }

    /// <summary>The required fields that are unset, in document order; empty when the document can be served.</summary>
    public IReadOnlyList<string> Missing { get; private init; } = [];

    public static InstanceDiscoverySettings Read(IConfiguration configuration, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        var section = configuration.GetSection("FrontendRuntime");

        string? Value(string key) =>
            Clean(environment($"FrontendRuntime__{key}") is { Length: > 0 } fromEnvironment ? fromEnvironment : section[key]);

        var apiBaseUrl = Url(Value("BLOCKS_PUBLIC_API_BASE_URL"));
        var routing = Value("BLOCKS_API_ROUTING") ?? GatewayRouting;
        var apiRouting = routing is GatewayRouting or OsHostRouting ? routing : null;
        var iamBaseUrl = Url(Value("BLOCKS_IAM_BASE_URL")) ?? Url(Value("BLOCKS_IDP_BASE_URL"));
        var rootTenantId = Value("BLOCKS_X_BLOCKS_KEY") ?? Clean(configuration["RootTenantId"]);

        List<string> missing = [];
        if (apiBaseUrl is null) missing.Add("apiBaseUrl");
        if (apiRouting is null) missing.Add("apiRouting");
        if (iamBaseUrl is null) missing.Add("iamBaseUrl");
        if (rootTenantId is null) missing.Add("rootTenantId");

        return new InstanceDiscoverySettings
        {
            Name = Value("BLOCKS_INSTANCE_NAME") ?? Value("BLOCKS_BASE_DOMAIN"),
            PlatformVersion = Value("BLOCKS_PLATFORM_VERSION"),
            ApiBaseUrl = apiBaseUrl,
            ApiRouting = apiRouting,
            IamBaseUrl = iamBaseUrl,
            OsBaseUrl = Url(Value("BLOCKS_OS_BASE_URL")),
            RootTenantId = rootTenantId,
            CliClientId = Value("BLOCKS_CLI_CLIENT_ID"),
            ConsoleClientId = Value("BLOCKS_OS_CLIENT_ID") ?? Value("BLOCKS_OIDC_CLIENT_ID"),
            LocalizationClientId = Value("BLOCKS_LOCALIZATION_CLIENT_ID"),
            Missing = missing,
        };
    }

    /// <summary>
    /// The 200 document. Rendered once when nothing depends on the request; otherwise <c>name</c> falls back to the
    /// request host and <c>osBaseUrl</c> to the request's public origin (after forwarded headers) when that is https
    /// or <c>http://localhost</c>, else <c>null</c>.
    /// </summary>
    public byte[] DocumentFor(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Name is not null && OsBaseUrl is not null)
        {
            return _staticDocument ??= Render(Name, OsBaseUrl);
        }

        var origin = RequestOrigin(request);
        return Render(Name ?? origin?.Host, OsBaseUrl ?? origin?.PublicUrl);
    }

    /// <summary><c>{"error":"discovery_not_configured","missing":[…]}</c>.</summary>
    public byte[] NotConfiguredBody()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("error", "discovery_not_configured");
            json.WriteStartArray("missing");
            foreach (var field in Missing)
            {
                json.WriteStringValue(field);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Trimmed, or <c>null</c> when blank or still holding a <c>__KEY__</c> placeholder.</summary>
    internal static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return PlaceholderPattern().IsMatch(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// The URL without trailing slashes when it is absolute https (or http on <c>localhost</c>) with no user info,
    /// query, fragment or empty path segment; otherwise <c>null</c>.
    /// </summary>
    internal static string? Url(string? value)
    {
        if (Clean(value) is not { } cleaned) return null;
        var trimmed = cleaned.TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return null;

        var https = uri.Scheme == Uri.UriSchemeHttps;
        var localhost = uri.Scheme == Uri.UriSchemeHttp && string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
        var plain = uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            && !uri.AbsolutePath.Contains("//", StringComparison.Ordinal);
        return (https || localhost) && plain ? trimmed : null;
    }

    /// <summary>The request's host and, when it is https or <c>http://localhost</c>, its public origin.</summary>
    internal static (string Host, string? PublicUrl)? RequestOrigin(HttpRequest request)
    {
        if (!request.Host.HasValue
            || !Uri.TryCreate($"{request.Scheme}://{request.Host.Value}", UriKind.Absolute, out var uri)
            || uri.AbsolutePath != "/" || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return null;
        }

        return (uri.Host, Url(uri.GetLeftPart(UriPartial.Authority)));
    }

    private byte[] Render(string? name, string? osBaseUrl)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", 1);
            json.WriteString("name", name);
            json.WriteString("serviceVersion", ServiceVersion);
            json.WriteString("platformVersion", PlatformVersion);
            json.WriteString("apiBaseUrl", ApiBaseUrl);
            json.WriteString("apiRouting", ApiRouting);
            json.WriteString("iamBaseUrl", IamBaseUrl);
            json.WriteString("osBaseUrl", osBaseUrl);
            json.WriteString("rootTenantId", RootTenantId);
            json.WriteString("oidcDiscoveryUrl", $"{IamBaseUrl}/{Uri.EscapeDataString(RootTenantId!)}/{OidcDiscoverySuffix}");
            json.WriteStartObject("clients");
            json.WriteString("cli", CliClientId);
            json.WriteString("console", ConsoleClientId);
            json.WriteString("localization", LocalizationClientId);
            json.WriteEndObject();
            json.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    [GeneratedRegex("__[A-Z][A-Z0-9_]*__", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex PlaceholderPattern();
}
