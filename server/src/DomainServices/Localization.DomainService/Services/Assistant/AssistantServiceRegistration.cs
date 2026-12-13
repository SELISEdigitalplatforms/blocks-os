using Localization.DomainService.Repositories.LocalizationAi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Localization.DomainService.Services
{
    public static class AssistantServiceRegistration
    {
        /// <summary>
        /// The singleton <see cref="AssistantService"/> with its own Azure OpenAI client and the Blocks Agents model
        /// resolver, shared by the API and the worker.
        /// The singleton holds one HttpClient for the life of the process, so its handler recycles pooled
        /// connections itself: a connection the Azure load balancer has silently dropped (idle about 4 minutes)
        /// is no longer reused, where a request sent on it would wait with no answer.
        /// </summary>
        public static IServiceCollection AddAssistantService(this IServiceCollection services)
        {
            services.AddHttpClient(AssistantService.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                {
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                    PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60)
                });

            // The in-process default; a host that scales out registers its own gate first and keeps it.
            services.TryAddSingleton<IAssistantConcurrencyGate>(new SemaphoreAssistantConcurrencyGate());

            // The Blocks Agents model catalogue, its key lookup and the per-project resolver (one cache per process).
            // Each host's area view rewrites the resolver's IConfiguration to localization's view.
            services.TryAddSingleton<IBlocksAgentsModelCatalog, BlocksAgentsModelCatalog>();
            services.TryAddSingleton<IBlocksAgentsModelKeyStore, BlocksAgentsModelKeyStore>();
            services.TryAddSingleton<ITranslationModelResolver, TranslationModelResolver>();

            // The project's model setting (read by the resolver while model selection is on) and the service behind
            // the Assistant model endpoints.
            services.TryAddSingleton<ILocalizationAiSettingsRepository, LocalizationAiSettingsRepository>();
            services.TryAddSingleton<ILocalizationAiSettingsService, LocalizationAiSettingsService>();

            services.AddSingleton<IAssistantService>(sp => ActivatorUtilities.CreateInstance<AssistantService>(
                sp, sp.GetRequiredService<IHttpClientFactory>().CreateClient(AssistantService.HttpClientName)));

            return services;
        }
    }
}
