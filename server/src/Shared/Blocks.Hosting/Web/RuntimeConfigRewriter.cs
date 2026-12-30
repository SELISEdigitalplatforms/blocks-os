using Microsoft.Extensions.Configuration;

namespace Blocks.Hosting.Web;

/// <summary>
/// Fills the console's <c>__BLOCKS_*__</c> runtime placeholders in the published web root at startup, as os's
/// <c>ProgramStartup.ApplyFrontendRuntimeSettings</c> does: each value comes from <c>FrontendRuntime:&lt;KEY&gt;</c>, with
/// a <c>FrontendRuntime__&lt;KEY&gt;</c> environment variable read first (the document source is added after the
/// environment source, so it would otherwise win). Tokens are the union of the five consoles' tokens (design §7.4);
/// values computed in code (data's <c>__BLOCKS_GRAPHQL_DEPRECATED_SINCE__</c>) are passed in. A blank value leaves
/// its token in place. Only .html, .js, .css and .json files are rewritten; logic's self-hosted <c>monaco</c> build
/// is skipped. Values are never logged.
/// </summary>
public static class RuntimeConfigRewriter
{
    /// <summary>The <c>FrontendRuntime</c> keys read by the five old Apis; token <c>__KEY__</c> for each.</summary>
    public static readonly IReadOnlyList<string> FrontendRuntimeKeys =
    [
        // os (import/blocks-os/server/Api/ProgramStartup.cs)
        "BLOCKS_API_BASE_URL",
        "BLOCKS_X_BLOCKS_KEY",
        "BLOCKS_GOOGLE_SITE_KEY",
        "BLOCKS_CONSTRUCT_URL",
        "BLOCKS_GITHUB_SSO_CLIENT_ID",
        "BLOCKS_APP_URL",
        "BLOCKS_IDP_BASE_URL",
        "BLOCKS_OS_URL",
        "BLOCKS_OIDC_CLIENT_ID",
        "BLOCKS_BASE_DOMAIN",
        "BLOCKS_IAM_BASE_URL",
        "BLOCKS_IAM_CALLBACK_URL",
        "BLOCKS_LOCALIZATION_BASE_URL",
        "BLOCKS_LOCALIZATION_CALLBACK_URL",
        "BLOCKS_AGENTS_BASE_URL",
        "BLOCKS_AGENTS_CALLBACK_URL",
        "BLOCKS_DATA_BASE_URL",
        "BLOCKS_DATA_CALLBACK_URL",
        "BLOCKS_OS_BASE_URL",
        "BLOCKS_OS_CALLBACK_URL",
        "BLOCKS_UTILITIES_BASE_URL",
        "BLOCKS_UTILITIES_CALLBACK_URL",
        "BLOCKS_LOGIC_BASE_URL",
        "BLOCKS_LOGIC_CALLBACK_URL",
        "BLOCKS_MONITOR_BASE_URL",
        "BLOCKS_MONITOR_CALLBACK_URL",
        "BLOCKS_RELEASE_BASE_URL",
        "BLOCKS_RELEASE_CALLBACK_URL",
        "BLOCKS_STUDIO_BASE_URL",
        "BLOCKS_STUDIO_CALLBACK_URL",
        "BLOCKS_IAM_CLIENT_ID",
        "BLOCKS_DATA_CLIENT_ID",
        "BLOCKS_LOCALIZATION_CLIENT_ID",
        "BLOCKS_AGENTS_CLIENT_ID",
        "BLOCKS_OS_CLIENT_ID",
        "BLOCKS_UTILITIES_CLIENT_ID",
        "BLOCKS_LOGIC_CLIENT_ID",
        "BLOCKS_MONITOR_CLIENT_ID",
        "BLOCKS_RELEASE_CLIENT_ID",
        "BLOCKS_STUDIO_CLIENT_ID",
        // the blocks-functions user API host the console calls directly (/api/fn)
        "BLOCKS_FUNCTIONS_BASE_URL",
        "BLOCKS_CNAME_BASE_URL",
        // billing's host: the console's checkout page calls its public checkout API (/checkout/v1)
        "BLOCKS_BILLING_BASE_URL",
        "BLOCKS_ALLOWED_SERVICES",
        "BLOCKS_ROLLBAR_CLIENT_TOKEN",
        "BLOCKS_ROLLBAR_ENV",
        // data (import/blocks-data/server/Api/Program.cs)
        "BLOCKS_DATA_IMPORT_SAMPLE_FILE",
        "BLOCKS_GRAPHQL_PUBLIC_URL",
        // localization (import/blocks-localization/server/Api/Program.cs)
        "BLOCKS_PUBLIC_API_BASE_URL",
    ];

    private static readonly string[] _extensions = [".html", ".js", ".css", ".json"];

    public static async Task RewriteRuntimeConfigAsync(
        string wwwroot,
        IConfiguration configuration,
        IReadOnlyDictionary<string, Func<IConfiguration, string?>> computed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wwwroot);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(computed);

        var section = configuration.GetSection("FrontendRuntime");

        // Scoped to these tokens on purpose: it must not reshuffle global config precedence.
        string? Resolve(string key) =>
            Environment.GetEnvironmentVariable($"FrontendRuntime__{key}") is { Length: > 0 } fromEnv
                ? fromEnv
                : section[key];

        var replacements = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in FrontendRuntimeKeys)
        {
            replacements[$"__{key}__"] = Resolve(key);
        }

        foreach (var (token, compute) in computed)
        {
            replacements[token] = compute(configuration);
        }

        // The self-hosted Monaco build is third-party code with no tokens; skipping it saves reading ~16 MB.
        var monacoRoot = Path.Combine(wwwroot, "monaco") + Path.DirectorySeparatorChar;

        var files = Directory.EnumerateFiles(wwwroot, "*", SearchOption.AllDirectories)
            .Where(path => !path.StartsWith(monacoRoot, StringComparison.Ordinal))
            .Where(path => _extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));

        foreach (var filePath in files)
        {
            var content = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
            var updated = content;

            foreach (var (token, value) in replacements)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    updated = updated.Replace(token, value, StringComparison.Ordinal);
                }
            }

            if (!content.Equals(updated, StringComparison.Ordinal))
            {
                await File.WriteAllTextAsync(filePath, updated).ConfigureAwait(false);
            }
        }
    }
}
