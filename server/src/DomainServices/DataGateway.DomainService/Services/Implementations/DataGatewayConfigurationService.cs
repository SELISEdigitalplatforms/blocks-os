using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.DataSources;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using Microsoft.Extensions.Options;

namespace DataGateway.DomainService.Services;

/// <summary>
/// Read-only access to the data-source root doc (<c>BlocksRootDb.DataServiceConfigurations</c>, <c>_id = TenantId</c>).
/// The config API (get/save/create) is owned by blocks-os; blocks-data never writes this doc.
/// </summary>
public class DataGatewayConfigurationService : IDataGatewayConfigurationService
{
    private readonly IDataSourceConfigStore _store;
    private readonly IOptionsMonitor<CrossSchemaAccessOptions>? _crossSchemaAccess;

    public DataGatewayConfigurationService(IDataSourceConfigStore store, IOptionsMonitor<CrossSchemaAccessOptions>? crossSchemaAccess = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _crossSchemaAccess = crossSchemaAccess;
    }

    public async Task<GatewayOptions?> GetOptionsAsync()
    {
        var root = await _store.GetRootAsync(TenantContext.GetTenantId());
        return root is null ? null : new GatewayOptions(
            root.IsCollectionNameEditable,
            root.CollectionNamePattern,
            root.AnalyticsConfiguration)
        {
            // Read per call, so a configuration change reaches the editors without a restart.
            CrossSchemaAccessRules = _crossSchemaAccess is null ? null : CrossSchemaPolicyChecks.LevelOf(_crossSchemaAccess).ToString()
        };
    }

    public async Task<bool> CanAccessAnalyticsAsync()
    {
        // The caller's own root doc (read only: analytics never creates a doc).
        var root = await _store.GetRootAsync(TenantContext.GetTenantId());
        return root?.AnalyticsConfiguration?.IsAccessibleAt(DateTime.UtcNow) == true;
    }
}
