using Blocks.Notifications;
using DataGateway.DomainService.Notifications;
using Blocks.DataAccess;
using FluentValidation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Schemas;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Services.RegexAssistant;
using DataGateway.DomainService.Validators;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Blocks.Genesis;
using Blocks.Secrets;
using DataGateway.DomainService.DataSources;
using DataGateway.DomainService.Authentication;
using DataGateway.DomainService.Helpers;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.Notifications;
using Blocks.Genesis.DataAccess.Evaluation;
using DataGateway.DomainService.Gateway;

namespace DataGateway.DomainService;

public static class ServiceRegistry
{
    public static void AddDataGatewayDomainServices(this IServiceCollection serviceCollection)
    {
        serviceCollection.RegisterSchemaServices();
        serviceCollection.RegisterGatewayServices();
    }

    public static void RegisterSchemaServices(this IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton<IDbRepository, DbRepository>();
        serviceCollection.AddBlocksNotifications();
        serviceCollection.AddBuiltInNotificationSender();
        serviceCollection.AddSingleton<ISchemaChangeNotifier, SchemaChangeNotifier>();
        serviceCollection.AddSingleton<IMutationNotifier, MutationNotifier>();
        serviceCollection.AddSingleton<DataGatewayTokenAuthenticator>();

        serviceCollection.AddCrossSchemaAccessOptions();
        serviceCollection.AddScoped<IDataGatewayConfigurationService, DataGatewayConfigurationService>();
        serviceCollection.AddScoped<SchemaDefinitionReferenceHelper>();
        serviceCollection.AddScoped<ISchemaDefinitionService, SchemaDefinitionService>();
        serviceCollection.AddScoped<ISchemaIndexService, SchemaIndexService>();
        serviceCollection.AddScoped<ISchemaChangeLogService, SchemaChangeLogService>();
        serviceCollection.AddScoped<IDataAccessService, DataAccessService>();
        serviceCollection.AddSingleton<IAccessGrantGuard, AccessGrantGuard>();
        serviceCollection.AddScoped<IMockDataService, MockDataService>();
        serviceCollection.AddScoped<IDataValidationService, DataValidationService>();
        serviceCollection.AddScoped<IGraphLogHistoryService, GraphLogHistoryService>();
        serviceCollection.AddHttpClient<IRegexAssistantService, RegexAssistantService>();
        serviceCollection.AddSingleton<ISchemaExportService, SchemaExportService>();
        serviceCollection.AddSingleton<SchemaImportValidator>();
        serviceCollection.AddSingleton<ISchemaImportService, SchemaImportService>();
        serviceCollection.AddSingleton<IGqlDbRepository, GqlDbRepository>();

        // Data-source secrets (data SPEC1 §3.5.1): Blocks Secrets (scoped services), a singleton resolver
        // (new scope per call, no value cache) and the BYO client cache (secret read only on a miss).
        serviceCollection.AddBlocksSecrets();
        serviceCollection.TryAddSingleton<IDataSourceSecretResolver, DataSourceSecretResolver>();
        serviceCollection.TryAddSingleton<IDataSourceConfigStore, DataSourceConfigStore>();
        serviceCollection.TryAddSingleton<IDataSourceClientFactory, DataSourceClientFactory>();
        serviceCollection.TryAddSingleton<IClusterRegistry, DriverClusterRegistry>();
        serviceCollection.TryAddSingleton<DataSourceClientCache>(sp => new DataSourceClientCache(
            sp.GetRequiredService<IDataSourceSecretResolver>(),
            sp.GetRequiredService<IDataSourceClientFactory>(),
            sp.GetRequiredService<IClusterRegistry>(),
            sp.GetRequiredService<ILogger<DataSourceClientCache>>()));
        serviceCollection.TryAddSingleton<IDataSourceClientCache>(sp => sp.GetRequiredService<DataSourceClientCache>());

        #region Validators
        serviceCollection.AddValidatorsFromAssemblyContaining<CreateSchemaDefinitionRequestValidator>();
        serviceCollection.AddScoped<IRequestValidator, RequestValidator>();
        #endregion

    }

    /// <summary>
    /// The cross-schema access switch (<see cref="CrossSchemaAccessOptions.Key"/>), read through
    /// <see cref="IOptionsMonitor{TOptions}"/> so a configuration change applies without a restart. An unknown value
    /// reads as Off.
    /// </summary>
    public static IServiceCollection AddCrossSchemaAccessOptions(this IServiceCollection serviceCollection)
    {
        serviceCollection.AddOptions<CrossSchemaAccessOptions>()
            .Configure<IConfiguration>((options, configuration) =>
                options.CrossSchemaAccessRules = CrossSchemaAccessOptions.Parse(configuration[CrossSchemaAccessOptions.Key]));
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Singleton<IOptionsChangeTokenSource<CrossSchemaAccessOptions>, ConfigurationChangeTokenSource<CrossSchemaAccessOptions>>(
            sp => new ConfigurationChangeTokenSource<CrossSchemaAccessOptions>(sp.GetRequiredService<IConfiguration>())));
        return serviceCollection;
    }

    public static void RegisterGatewayServices(this IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton<IGqlDbRepository, GqlDbRepository>();
        serviceCollection.AddSingleton<SchemaAssembler>();
        serviceCollection.AddSingleton<IDataChangeEventPublisher, DataChangeEventPublisher>();
        // One registration for every area (AddBlocksDataAccess is not idempotent); it also registers the principal accessor.
        serviceCollection.AddBlocksDataAccessOnce();
        serviceCollection.AddSingleton<AfterWriteQueue>();
        serviceCollection.AddSingleton<IAfterWriteQueue>(sp => sp.GetRequiredService<AfterWriteQueue>());
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<AfterWriteQueue>());
        serviceCollection.AddSingleton<IGatewayDataEngine>(sp => new MongoGatewayDataEngine(
            sp.GetRequiredService<IGqlDbRepository>(),
            sp.GetRequiredService<IDataAccessPolicyResolutionService>(),
            sp.GetRequiredService<IAccessPrincipalAccessor>(),
            sp.GetRequiredService<ILogger<MongoGatewayDataEngine>>(),
            sp.GetRequiredService<IConfiguration>().GetValue<int?>(MongoGatewayDataEngine.MaxPageSizeKey),
            sp.GetRequiredService<IDataChangeEventPublisher>(),
            sp.GetRequiredService<IMutationNotifier>(),
            sp.GetRequiredService<IAfterWriteQueue>()));
        // Cross-schema access rules: the gateway's own runner, registered as itself so the Genesis IAccessLookupRunner /
        // AccessLookupResolver registered by AddBlocksDataAccess (for DataAccessResolver) stay as they are; the step
        // builds its resolver on this runner. The step's per-request memo lives in HttpContext.Items.
        serviceCollection.AddHttpContextAccessor();
        serviceCollection.AddSingleton<GatewayAccessLookupRunner>();
        serviceCollection.AddSingleton<IAccessLookupStep, AccessLookupStep>();
        serviceCollection.AddSingleton<ISchemaVersionStore, SchemaVersionStore>();
        serviceCollection.AddSingleton<ISchemaSnapshotStore>(sp => new SchemaSnapshotStore(sp.GetRequiredService<IDbRepository>()));
        serviceCollection.AddSingleton<IEntityViewStore>(sp => new EntityViewStore(sp.GetRequiredService<IDbRepository>()));
        serviceCollection.AddSingleton<ISchemaPublishService, SchemaPublishService>();
        serviceCollection.AddSingleton<ILiveSchemaCatalog, LiveSchemaCatalog>();
    }
}
