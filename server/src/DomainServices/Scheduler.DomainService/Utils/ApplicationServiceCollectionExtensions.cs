using Blocks.Distributed;
using Blocks.Genesis;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Scheduler.DomainService.Consumers;
using Scheduler.DomainService.Events;
using Scheduler.DomainService.Repositories;
using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Utils
{
    public static class ApplicationServiceCollectionExtensions
    {
        // Called by Api, Worker and Scheduler.Worker.
        public static IServiceCollection AddSchedulerServices(this IServiceCollection services)
        {
            services.AddSingleton<IScheduleRepository, ScheduleRepository>();
            services.AddSingleton<IScheduleService, ScheduleService>();
            services.AddSingleton<IScheduleExecutionRepository, ScheduleExecutionRepository>();
            services.AddSingleton<IScheduleExecutionQueryService, ScheduleExecutionQueryService>();
            return services;
        }

        /// <summary>
        /// Scheduler.Worker ONLY. Hosts Hangfire + the execution (fire) side + the registry consumers + reseed.
        /// Hangfire's storage is shared by every replica: Hangfire.Mongo in database <paramref name="hangfireDatabase"/>
        /// (<see cref="SchedulerHangfireStorage.DatabaseName"/>) on the cluster of <paramref name="mongoConnectionString"/>;
        /// it connects when Hangfire is first resolved. Every apply takes a Redis lock (<c>AddBlocksDistributed</c>).
        /// </summary>
        public static IServiceCollection AddSchedulerWorkerServices(
            this IServiceCollection services, string mongoConnectionString, string hangfireDatabase = SchedulerHangfireStorage.DatabaseName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(mongoConnectionString);
            // Every fire first claims its occurrence, so a requeued run never sends twice.
            services.AddSingleton(_ => SchedulerHangfireStorage.CreateClaims(mongoConnectionString, hangfireDatabase));
            services.AddOptions<SchedulerOptions>().BindConfiguration(SchedulerOptions.SectionName);
            services.TryAddSingleton(TimeProvider.System);
            services.AddSingleton(provider => new OccurrenceGuardFilter(
                provider.GetRequiredService<OccurrenceClaims>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<OccurrenceGuardFilter>>(),
                provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<SchedulerOptions>>().Value.MaxStartDelay));
            services.AddHangfire((provider, configuration) => configuration
                .UseStorage(SchedulerHangfireStorage.Create(mongoConnectionString, hangfireDatabase))
                .UseFilter(provider.GetRequiredService<OccurrenceGuardFilter>()));
            services.AddHangfireServer((provider, options) => SchedulerHangfireStorage.ConfigureServer(
                options, provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<SchedulerOptions>>().Value.WorkerCount));
            // The host waits for Hangfire's shutdown (a running webhook call) before it gives up.
            services.Configure<HostOptions>(options =>
            {
                var needed = SchedulerHangfireStorage.ShutdownTimeout + TimeSpan.FromSeconds(15);
                if (options.ShutdownTimeout < needed)
                {
                    options.ShutdownTimeout = needed;
                }
            });
            services.AddBlocksDistributed();
            services.TryAddSingleton(TimeProvider.System);
            services.AddOptions<ScheduleApplyOptions>();
            services.AddOptions<ScheduleExecutionHistoryOptions>().BindConfiguration(ScheduleExecutionHistoryOptions.SectionName);
            services.AddSingleton<IScheduleExecutionRecorder, ScheduleExecutionRecorder>();
            services.AddSingleton<SchedulePublisherService>();
            services.AddSingleton<IScheduleJobRegistry, ScheduleJobRegistry>();
            services.AddSingleton<IConsumer<ScheduleJobUpsertedEvent>, ScheduleJobUpsertedConsumer>();
            services.AddSingleton<IConsumer<ScheduleJobDeletedEvent>, ScheduleJobDeletedConsumer>();
            services.AddHostedService<SchedulerReseedHostedService>();
            // One replica (Redis lease) reconciles every schedule on an interval: Genesis acks a message whose consumer
            // failed, so a missed upsert or delete is caught here.
            services.AddOptions<SchedulerReconcileOptions>().BindConfiguration(SchedulerReconcileOptions.SectionName);
            services.AddHostedService<SchedulerReconcileHostedService>();
            return services;
        }
    }
}
