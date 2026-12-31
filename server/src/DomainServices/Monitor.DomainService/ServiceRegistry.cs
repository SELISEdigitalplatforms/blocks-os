using Monitor.DomainService.Shared.DataAccess;
using Monitor.DomainService.Shared.Services;
using Monitor.DomainService.Shared.Utilities;
using Monitor.DomainService.Alert.Services;
using Monitor.DomainService.AlertRecipients.Models;
using Monitor.DomainService.AlertRecipients.Services;
using Monitor.DomainService.Health.HealthWorkerService;
using Monitor.DomainService.Health.Services;
using Monitor.DomainService.Monitor.Models;
using Monitor.DomainService.Monitor.MonitorIncidentService;
using Monitor.DomainService.Monitor.Reports;
using Monitor.DomainService.Monitor.Services;
using Monitor.DomainService.Validators;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monitor.DomainService.Health;

namespace Monitor.DomainService
{
    public static class ServiceRegistry
    {
        /// <summary>
        /// Everything the Api, the workers and the bundled driver share. Registers no hosted service: the scheduler and
        /// the health-check loop run only in Monitor.Worker, under its leader lease (<c>MonitorLeaderService</c>).
        /// </summary>
        public static void AddMonitorServices(this IServiceCollection services)
        {
            services.AddMonitorDataAccess();
            services.AddSingleton<IDatabasePlacementDiagnostics, DatabasePlacementDiagnostics>();

            services.AddSingleton<IMonitorConfigurationService, MonitorConfigurationService>();
            services.AddSingleton<IMonitorConfigurationRepoService, MonitorConfigurationRepoService>();
            services.AddSingleton<IMonitorPingService, MonitorPingService>();
            services.AddSingleton<IMonitorSchedulerService, MonitorSchedulerService>();
            services.AddSingleton<IMonitorQueueManager, MonitorQueueManager>();
            services.AddSingleton<IMonitorIncidentService, MonitorIncidentService>();
            services.AddSingleton<IMonitorIncidentRepoService, MonitorIncidentRepoService>();
            services.AddSingleton<IUptimeReportService, UptimeReportService>();
            services.AddSingleton<IHttpHelperServices, HttpHelperServices>();
            // Monitor URLs come from users: the check client connects to public addresses only.
            services.AddSingleton<IMonitorOutboundGuard>(_ => new MonitorOutboundGuard());
            services.AddHttpClient(MonitorOutboundGuard.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(sp =>
                    MonitorOutboundGuard.CreatePrimaryHandler(sp.GetRequiredService<IMonitorOutboundGuard>()));
            services.AddSingleton<NotificationAlertService>();
            services.AddSingleton<AlertRepoService>();
            services.AddSingleton<IIncidentNotificationSender, IncidentNotificationSender>();
            services.AddSingleton<AlertMailPasswordResolver>();
            services.AddSingleton<EmailAlertService>();
            services.AddSingleton<HealthConfigurationService>();
            services.AddSingleton<HealthConfigurationRepoService>();
            services.AddSingleton<HealthIncidentService>();
            services.AddSingleton<HealthQueueManager>();
            services.AddSingleton<HealthCheckService>();
            // In-memory unless a host registered a shared store first (the Api and Monitor.Worker use Redis).
            services.TryAddSingleton<IHeartbeatStore, InMemoryHeartbeatStore>();
            services.AddTransient<IValidator<SaveMonitorConfigurationRequest>, SaveMonitorConfigurationRequestValidator>();
            services.AddTransient<IValidator<UpdateMonitorConfigurationRequest>, UpdateMonitorConfigurationRequestValidator>();
            services.AddSingleton<IAlertRecipientStore, AlertRecipientStore>();
            services.AddSingleton<IAlertRecipientService, AlertRecipientService>();
            services.AddSingleton<IAlertRecipientReconciler, AlertRecipientReconciler>();
            services.AddTransient<IValidator<SaveAlertRecipientRequest>, SaveAlertRecipientRequestValidator>();

        }
    }
}
