using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mail.DomainService.Ses
{
    public static class SesServiceCollectionExtensions
    {
        /// <summary>
        /// The SES receiver (old MailBoxSyncService's <c>SesEventsController</c> services): the processor, the SNS
        /// signature validator and its certificate source, and the outgoing mail recorder. Both HTTP clients are bounded
        /// in time and follow no redirect (a validated amazonaws.com URL must not bounce the request elsewhere).
        /// </summary>
        public static IServiceCollection AddSesReceiver(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.AddHttpClient(SnsEventProcessor.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
                .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
            services.AddHttpClient(HttpSnsCertificateSource.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
                .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
            services.TryAddSingleton<ISnsCertificateSource, HttpSnsCertificateSource>();
            services.TryAddSingleton<ISnsMessageValidator, SnsMessageValidator>();
            services.TryAddSingleton<ISesOutgoingMailRecorder, SesOutgoingMailRecorder>();
            services.TryAddSingleton<ISnsEventProcessor, SnsEventProcessor>();
            return services;
        }
    }
}
