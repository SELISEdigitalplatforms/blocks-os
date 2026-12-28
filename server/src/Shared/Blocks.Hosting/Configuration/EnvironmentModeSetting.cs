using Microsoft.Extensions.Configuration;

namespace Blocks.Hosting.Configuration;

/// <summary>
/// Copies a Genesis mode setting from configuration into the environment variable of the same name, which is the only
/// place Genesis reads it. Shared by <see cref="RootTenantGuardModeSetting"/> and <see cref="MemberAccessModeSetting"/>.
/// </summary>
internal static class EnvironmentModeSetting
{
    /// <summary>
    /// Copies <c>configuration[key]</c> into the environment variable <paramref name="key"/> when that variable is not
    /// set. Returns the value copied, or <c>null</c> when nothing was copied.
    /// </summary>
    public static string? Apply(
        string key,
        IConfiguration configuration,
        Func<string, string?>? readEnvironment,
        Action<string, string?>? writeEnvironment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        readEnvironment ??= Environment.GetEnvironmentVariable;
        writeEnvironment ??= Environment.SetEnvironmentVariable;

        if (!string.IsNullOrWhiteSpace(readEnvironment(key)))
        {
            return null;
        }

        var configured = configuration[key]?.Trim();
        if (string.IsNullOrEmpty(configured))
        {
            return null;
        }

        writeEnvironment(key, configured);
        return configured;
    }
}
