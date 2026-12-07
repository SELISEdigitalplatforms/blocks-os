using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blocks.DataTransfer;

public static class DataTransferServiceCollectionExtensions
{
    /// <summary>
    /// Binds and validates <see cref="DataTransferOptions"/> (section <c>DataTransfer</c>, checked at start) and
    /// registers <see cref="IDataTransferHelper"/> as scoped. Needs <c>ISecretService</c> (<c>AddBlocksSecrets</c>) and
    /// Genesis's <c>ITenants</c>. Calling it again changes nothing.
    /// </summary>
    public static IServiceCollection AddDataTransfer(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (services.Any(d => d.ServiceType == typeof(IDataTransferHelper))) return services;

        services.AddOptions<DataTransferOptions>()
            .Bind(configuration.GetSection(DataTransferOptions.SectionName))
            .Validate(o => o.MaxImportFileBytes > 0, $"{DataTransferOptions.SectionName}:{nameof(DataTransferOptions.MaxImportFileBytes)} must be positive.")
            .Validate(o => o.MaxImportItems > 0, $"{DataTransferOptions.SectionName}:{nameof(DataTransferOptions.MaxImportItems)} must be positive.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IDataTransferHelper, DataTransferHelper>();
        return services;
    }
}
