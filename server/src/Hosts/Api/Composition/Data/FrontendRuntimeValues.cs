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

    /// <summary>
    /// <c>BLOCKS_ALLOWED_SERVICES</c>: the configured value (<c>FrontendRuntime:BLOCKS_ALLOWED_SERVICES</c>, or its
    /// environment variable, as the rewriter reads it) when set, else <see cref="DefaultAllowedServices"/>.
    /// </summary>
    public static string? AllowedServices(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        const string key = "BLOCKS_ALLOWED_SERVICES";
        var value = Environment.GetEnvironmentVariable($"FrontendRuntime__{key}") is { Length: > 0 } fromEnv
            ? fromEnv
            : configuration.GetSection("FrontendRuntime")[key];
        return string.IsNullOrWhiteSpace(value) ? DefaultAllowedServices : value.Trim();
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
