using Blocks.Genesis;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Repositories.UilmStorage;
using Localization.DomainService.Validation;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Storage.DomainService.Storage;

namespace Localization.DomainService.Tests.Registration
{
    /// <summary>One registry for the Api area and the worker; the two old registries had drifted apart.</summary>
    public class AddLocalizationServicesTests
    {
        /// <summary>What a host provides before it adds the localization services.</summary>
        private static ServiceCollection HostServices()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ChatGptTemperature"] = "0.1",
            }).Build());
            services.AddSingleton(Mock.Of<IMessageClient>());
            services.AddSingleton(Mock.Of<IDbContextProvider>());
            services.AddSingleton(Mock.Of<ICacheClient>());
            services.AddSingleton(Mock.Of<ITenants>());
            services.AddSingleton(Mock.Of<IBlocksSecret>());
            services.AddSingleton(Mock.Of<IActionPublisher>());
            services.AddSingleton(Mock.Of<ICryptoService>());
            services.AddSingleton(Mock.Of<IHttpService>());
            return services;
        }

        private static ServiceProvider Build(Action<IServiceCollection>? before = null)
        {
            var services = HostServices();
            before?.Invoke(services);
            services.AddLocalizationServices(Mock.Of<ILocalizationSecret>());
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        }

        [Fact]
        public void Builds_with_ValidateOnBuild_and_ValidateScopes()
        {
            using var provider = Build();

            provider.Should().NotBeNull();
        }

        public static IEnumerable<object[]> ServicesTheApiResolved() => new[]
        {
            typeof(IModuleManagementService), typeof(ILanguageManagementService), typeof(IKeyManagementService),
            typeof(IGlossaryManagementService), typeof(IGlossaryMigrationService), typeof(IAssistantService),
            typeof(IUilmFileReader), typeof(IUilmFilePublisher), typeof(IUilmMaintenanceService), typeof(IUilmMaintenanceQueue),
            typeof(INotificationService), typeof(IWebHookService), typeof(IHttpHelperServices), typeof(IBlocksWebhookRepository),
            typeof(IValidator<GetKeysRequest>), typeof(IValidator<DeleteKeysRequest>), typeof(IValidator<UpdateFileRequest>),
            typeof(IValidator<Glossary>), typeof(IValidator<Key>), typeof(IValidator<Module>), typeof(IValidator<Language>),
        }.Select(t => new object[] { t });

        public static IEnumerable<object[]> ServicesTheWorkerResolved() => new[]
        {
            typeof(IEnvironmentDataMigrationRepository), typeof(IModuleRepository), typeof(ILanguageRepository),
            typeof(IKeyRepository), typeof(IGlossaryRepository), typeof(IKeyTimelineRepository),
            typeof(ILocalizationUniquenessRepository), typeof(ILanguageFileGenerationHistoryRepository),
            typeof(IUilmStoredFileRepository), typeof(IUilmStorageSettingsRepository), typeof(IUilmPublishCounterRepository),
            typeof(XlsxOutputGeneratorService), typeof(JsonOutputGeneratorService), typeof(CsvOutputGeneratorService),
            typeof(XlfOutputGeneratorService), typeof(IValidator<TranslateBlocksLanguageKeyRequest>),
            typeof(IValidator<TranslateBlocksLanguageKeysRequest>),
        }.Select(t => new object[] { t });

        [Theory]
        [MemberData(nameof(ServicesTheApiResolved))]
        public void Resolves_what_the_old_api_resolved(Type service)
        {
            using var provider = Build();

            provider.GetRequiredService(service).Should().NotBeNull();
        }

        [Theory]
        [MemberData(nameof(ServicesTheWorkerResolved))]
        public void Resolves_what_the_old_worker_resolved(Type service)
        {
            using var provider = Build();

            provider.GetRequiredService(service).Should().NotBeNull();
        }

        [Fact]
        public void Registers_the_default_assistant_gate_unless_the_host_registered_its_own()
        {
            using var withDefault = Build();
            withDefault.GetRequiredService<IAssistantConcurrencyGate>().Should().BeOfType<SemaphoreAssistantConcurrencyGate>();

            var custom = Mock.Of<IAssistantConcurrencyGate>();
            using var withHostGate = Build(s => s.AddSingleton(custom));
            withHostGate.GetRequiredService<IAssistantConcurrencyGate>().Should().BeSameAs(custom);
        }

        [Fact]
        public void Issue304_H13_registers_the_import_download_client_with_its_timeout()
        {
            using var provider = Build();

            using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(global::Localization.DomainService.Services.Import.UilmImportFileReader.HttpClientName);

            client.Timeout.Should().Be(TimeSpan.FromMinutes(10));
            global::Localization.DomainService.Services.Import.UilmImportLimits.DownloadTimeout.Should().Be(TimeSpan.FromMinutes(10));
        }

        [Fact]
        public void Registers_each_service_once()
        {
            var services = HostServices();
            services.AddLocalizationServices(Mock.Of<ILocalizationSecret>());

            var duplicates = services.Where(d => d.ImplementationType is not null)
                .GroupBy(d => (d.ServiceType, d.ImplementationType)).Where(g => g.Count() > 1)
                .Select(g => $"{g.Key.ServiceType.Name} -> {g.Key.ImplementationType!.Name}").ToList();
            duplicates.Should().BeEmpty();
        }

        [Fact]
        public void Spec40_resolves_the_glossary_history_and_gives_the_recorder_to_the_glossary_and_module_services()
        {
            using var provider = Build();

            provider.GetRequiredService<IGlossaryHistoryRepository>().Should().BeOfType<GlossaryHistoryRepository>();
            provider.GetRequiredService<IGlossaryHistoryService>().Should().BeOfType<GlossaryHistoryService>();
            var recorder = provider.GetRequiredService<IGlossaryHistoryRecorder>();
            RecorderOf(provider.GetRequiredService<IGlossaryManagementService>()).Should().BeSameAs(recorder);
            RecorderOf(provider.GetRequiredService<IModuleManagementService>()).Should().BeSameAs(recorder);
        }

        private static object? RecorderOf(object service) =>
            service.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Single(f => f.FieldType == typeof(IGlossaryHistoryRecorder)).GetValue(service);
    }
}
