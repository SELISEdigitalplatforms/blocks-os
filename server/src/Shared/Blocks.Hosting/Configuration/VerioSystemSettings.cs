using Microsoft.Extensions.DependencyInjection;

namespace Blocks.Hosting.Configuration;

/// <summary>The <c>VerioSystemSettings</c> section; one copy for every worker host.</summary>
public class VerioSystemSettings
{
    public const string SectionName = "VerioSystemSettings";

    public string ApiKey { get; set; } = string.Empty;
    public string BaseUri { get; set; } = string.Empty;
}

public static class VerioSystemSettingsExtensions
{
    public static IServiceCollection AddVerioSystemSettings(this IServiceCollection services)
    {
        services.AddOptions<VerioSystemSettings>().BindConfiguration(VerioSystemSettings.SectionName);
        return services;
    }
}
