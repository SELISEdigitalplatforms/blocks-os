using Microsoft.Extensions.Configuration;

namespace Api.Composition.Data;

/// <summary>Values the host injects into the console's <c>runtime-config.js</c> that do not come from the <c>FrontendRuntime</c> section.</summary>
public static class FrontendRuntimeValues
{
    /// <summary>Configuration key that holds the date the GraphQL API is deprecated since.</summary>
    public const string GraphQLDeprecatedSinceKey = "DataGateway:GraphQL:DeprecatedSince";

    /// <summary>
    /// What genesis's header app switcher lists unless configured: the external apps only. The five areas
    /// (os, data, logic, localization, monitor) are one app now, with their own launcher in the shell.
    /// </summary>
    public const string DefaultAllowedServices = "blocks-iam,blocks-agents,blocks-utilities,blocks-release,blocks-studio";

    /// <summary>The five areas served by this app; the switcher never lists them (they are reached through the launcher).</summary>
    private static readonly HashSet<string> _mergedAreas = new(StringComparer.OrdinalIgnoreCase)
    {
        "blocks-os", "blocks-data", "blocks-logic", "blocks-localization", "blocks-monitor",
    };

    /// <summary>
    /// <c>BLOCKS_ALLOWED_SERVICES</c>: the configured value (<c>FrontendRuntime:BLOCKS_ALLOWED_SERVICES</c>, or its
    /// environment variable, as the rewriter reads it) without the five areas, else <see cref="DefaultAllowedServices"/>.
    /// The secret document is merged from the old consoles' documents, whose value names the five areas; listed, they would
    /// send the switcher to the old hosts.
    /// </summary>
    public static string? AllowedServices(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        const string key = "BLOCKS_ALLOWED_SERVICES";
        var value = Environment.GetEnvironmentVariable($"FrontendRuntime__{key}") is { Length: > 0 } fromEnv
            ? fromEnv
            : configuration.GetSection("FrontendRuntime")[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return DefaultAllowedServices;
        }

        var external = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(id => !_mergedAreas.Contains(id))
            .ToList();
        return external.Count == 0 ? DefaultAllowedServices : string.Join(',', external);
    }

    /// <summary>The configured deprecation date, trimmed, or <c>null</c> when it is unset or blank.</summary>
    /// <remarks>Reads the raw string so the Api project does not depend on the GraphQL project.</remarks>
    public static string? GraphQLDeprecatedSince(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration[GraphQLDeprecatedSinceKey];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
