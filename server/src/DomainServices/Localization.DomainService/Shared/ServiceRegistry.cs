using Blocks.Extension.DependencyInjection;
using Blocks.Secrets;
using DomainService.Storage;
using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.UilmStorage;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Utilities;
using Localization.DomainService.Validation;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using Storage.DomainService.Storage.Validators;
using System;
using System.Collections.Generic;
using System.Text;

namespace Localization.DomainService.Shared
{
    public static class ServiceRegistry
    {
        /// <summary>
        /// Everything the localization Api area and the localization worker resolve, in one place (the two old
        /// registries had drifted: the worker lacked the Api's validators and <see cref="IGlossaryMigrationService"/>,
        /// the Api lacked <see cref="IEnvironmentDataMigrationRepository"/> and the file generators).
        /// Message consumers stay with the worker host.
        /// A host that runs several replicas registers its own <see cref="IAssistantConcurrencyGate"/> before this call;
        /// otherwise the in-process default (8 calls at once) is used.
        /// </summary>
        /// <param name="localizationSecret">The secret loaded from the vault; when null it is loaded from the vault on first use.</param>
        public static IServiceCollection AddLocalizationServices(this IServiceCollection services, ILocalizationSecret? localizationSecret = null)
        {
            if (localizationSecret is not null)
                services.AddSingleton(localizationSecret);
            else
                services.TryAddSingleton<ILocalizationSecret>(_ => LocalizationSecret.ProcessBlocksSecret().GetAwaiter().GetResult());

            services.AddSingleton<IModuleManagementService, ModuleManagementService>();
            services.AddSingleton<IModuleRepository, ModuleRepository>();
            services.AddSingleton<IValidator<Module>, ModuleValidator>();

            services.AddSingleton<ILanguageManagementService, LanguageManagementService>();
            services.AddSingleton<ILanguageRepository, LanguageRepository>();
            services.AddSingleton<IValidator<Language>, LanguageValidator>();

            services.AddSingleton<StorageHelper>();
            services.AddHttpClient(StorageHelper.HttpClientName);

            services.AddSingleton<IKeyManagementService, KeyManagementService>();
            services.AddSingleton<IKeyRepository, KeyRepository>();
            services.AddSingleton<ILocalizationUniquenessRepository, LocalizationUniquenessRepository>();
            services.AddSingleton<Repositories.Import.IUilmImportReviewRepository, Repositories.Import.UilmImportReviewRepository>();
            services.AddSingleton<Services.Import.UilmImportFileAccess>();
            services.AddSingleton<Services.Import.IUilmImportReviewService, Services.Import.UilmImportReviewService>();
            services.AddSingleton<Services.Import.IUilmImportAnalysisService, Services.Import.UilmImportAnalysisService>();
            services.AddHttpClient(Services.Import.UilmImportFileReader.HttpClientName, client => client.Timeout = Services.Import.UilmImportLimits.DownloadTimeout);
            services.AddSingleton<IKeyTimelineRepository, KeyTimelineRepository>();
            services.AddSingleton<ILanguageFileGenerationHistoryRepository, LanguageFileGenerationHistoryRepository>();
            services.AddSingleton<IEnvironmentDataMigrationRepository, EnvironmentDataMigrationRepository>();
            services.AddSingleton<IValidator<Key>, KeyValidator>();
            services.AddSingleton<IValidator<TranslateBlocksLanguageKeyRequest>, TranslateBlocksLanguageKeyRequestValidator>();
            services.AddSingleton<IValidator<TranslateBlocksLanguageKeysRequest>, TranslateBlocksLanguageKeysRequestValidator>();
            services.AddSingleton<IValidator<GetKeysRequest>, GetKeysRequestValidator>();
            services.AddSingleton<IValidator<DeleteKeysRequest>, DeleteKeysRequestValidator>();
            services.AddSingleton<IValidator<GetKeyTimelineRequest>, GetKeyTimelineRequestValidator>();
            services.AddSingleton<IValidator<GetLocalizationTimelineRequest>, GetLocalizationTimelineRequestValidator>();
            services.AddSingleton<IValidator<GetTimelineByOperationIdRequest>, GetTimelineByOperationIdRequestValidator>();

            services.AddSingleton<XlsxOutputGeneratorService>();
            services.AddSingleton<JsonOutputGeneratorService>();
            services.AddSingleton<CsvOutputGeneratorService>();
            services.AddSingleton<XlfOutputGeneratorService>();

            // UILM files in Storage (#348): options with code defaults, the ledger/settings/counter repositories,
            // the publisher (worker), the reader with its own size-limited cache (API) and maintenance.
            services.AddSingleton(sp => new UilmStorageInfrastructure(
                new UilmStorageOptions(), sp.GetRequiredService<IHttpClientFactory>(), TimeProvider.System));
            services.AddSingleton<IUilmStoredFileRepository, UilmStoredFileRepository>();
            services.AddSingleton<IUilmStorageSettingsRepository, UilmStorageSettingsRepository>();
            services.AddSingleton<IUilmPublishCounterRepository, UilmPublishCounterRepository>();
            services.AddSingleton<IUilmFilePublisher, UilmFilePublisher>();
            services.AddSingleton<IUilmFileReader, UilmFileReader>();
            services.AddSingleton<IUilmMaintenanceService, UilmMaintenanceService>();
            services.AddSingleton<IUilmMaintenanceQueue, UilmMaintenanceQueue>();
            services.AddHttpClient(UilmStorageHttp.ClientName);

            services.AddBlocksSecrets();
            services.RegisterBlocksStorageServices();

            services.AddAssistantService();

            services.AddSingleton<INotificationService, NotificationService>();
            services.AddSingleton<IHttpHelperServices, HttpHelperServices>();
            services.AddSingleton<IWebHookService, WebHookService>();
            services.AddSingleton<IBlocksWebhookRepository, BlocksWebhookRepository>();

            services.AddSingleton<IGlossaryManagementService, GlossaryManagementService>();
            services.AddSingleton<IGlossaryRepository, GlossaryRepository>();
            services.AddSingleton<IValidator<Glossary>, GlossaryValidator>();
            services.AddSingleton<IGlossaryMigrationService, GlossaryMigrationService>();
            services.AddSingleton<IGlossaryHistoryRepository, GlossaryHistoryRepository>();
            services.AddSingleton<IGlossaryHistoryRecorder, GlossaryHistoryRecorder>();
            services.AddSingleton<IGlossaryHistoryService, GlossaryHistoryService>();
            services.AddGlossaryTerminology();

            return services;
        }
    }
}
