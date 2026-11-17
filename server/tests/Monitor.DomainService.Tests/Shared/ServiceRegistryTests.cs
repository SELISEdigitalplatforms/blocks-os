using System.Linq;
using Monitor.DomainService;
using Monitor.DomainService.Monitor.Services;
using Monitor.DomainService.Shared.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Monitor.DomainService.Tests.Shared
{
    public class ServiceRegistryTests
    {
        [Fact]
        public void AddMonitorServices_RegistersDomainServices()
        {
            var services = new ServiceCollection();

            services.AddMonitorServices();

            // Interfaces are registered against their concrete implementations.
            services.Should().Contain(d => d.ServiceType == typeof(IMonitorConfigurationService)
                && d.ImplementationType == typeof(MonitorConfigurationService));
            services.Should().Contain(d => d.ServiceType == typeof(IMonitorConfigurationRepoService)
                && d.ImplementationType == typeof(MonitorConfigurationRepoService));
            services.Should().Contain(d => d.ServiceType == typeof(IHttpHelperServices)
                && d.ImplementationType == typeof(HttpHelperServices));
        }

        [Fact]
        public void AddMonitorServices_RegistersHostedServiceAndValidators()
        {
            var services = new ServiceCollection();

            services.AddMonitorServices();

            // The request validators (monitor save, monitor update, alert recipient save) are registered as transients.
            // The health-check loop is background work: see AddMonitorBackgroundWork.
            services.Count(d => d.ServiceType.Name.StartsWith("IValidator")).Should().Be(3);
        }

        [Fact]
        public void AddMonitorServices_RegistersNoHostedService()
        {
            var services = new ServiceCollection();

            services.AddMonitorServices();

            services.Should().NotContain(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService));
            services.Should().NotContain(d => d.ImplementationType == typeof(global::Monitor.DomainService.Health.Services.HealthCheckBackgroundWorker));
        }

        [Fact]
        public void AddMonitorServices_RegistersAnInMemoryHeartbeatStoreAsTheDefault()
        {
            var services = new ServiceCollection();

            services.AddMonitorServices();

            services.Should().ContainSingle(d => d.ServiceType == typeof(global::Monitor.DomainService.Health.IHeartbeatStore)
                && d.ImplementationType == typeof(global::Monitor.DomainService.Health.InMemoryHeartbeatStore));
        }

        [Fact]
        public void AddMonitorServices_KeepsAHeartbeatStoreRegisteredBeforeIt()
        {
            var services = new ServiceCollection();
            services.AddSingleton<global::Monitor.DomainService.Health.IHeartbeatStore>(new global::Monitor.DomainService.Health.InMemoryHeartbeatStore());

            services.AddMonitorServices();

            services.Count(d => d.ServiceType == typeof(global::Monitor.DomainService.Health.IHeartbeatStore)).Should().Be(1);
        }

        [Fact]
        public void AddMonitorBackgroundWork_RegistersTheHealthCheckWorker()
        {
            var services = new ServiceCollection();

            services.AddMonitorBackgroundWork();

            services.Should().ContainSingle(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                && d.ImplementationType == typeof(global::Monitor.DomainService.Health.Services.HealthCheckBackgroundWorker));
        }

        [Fact]
        public void AddMonitorServices_RegistersTheAlertRecipientServices()
        {
            var services = new ServiceCollection();

            services.AddMonitorServices();

            services.Should().Contain(d => d.ServiceType == typeof(global::Monitor.DomainService.AlertRecipients.Services.IAlertRecipientService)
                && d.ImplementationType == typeof(global::Monitor.DomainService.AlertRecipients.Services.AlertRecipientService));
            services.Should().Contain(d => d.ServiceType == typeof(global::Monitor.DomainService.AlertRecipients.Services.IAlertRecipientStore)
                && d.ImplementationType == typeof(global::Monitor.DomainService.AlertRecipients.Services.AlertRecipientStore));
            services.Should().Contain(d => d.ServiceType == typeof(global::Monitor.DomainService.AlertRecipients.Services.IAlertRecipientReconciler)
                && d.ImplementationType == typeof(global::Monitor.DomainService.AlertRecipients.Services.AlertRecipientReconciler));
            services.Should().Contain(d => d.ServiceType == typeof(FluentValidation.IValidator<global::Monitor.DomainService.AlertRecipients.Models.SaveAlertRecipientRequest>)
                && d.ImplementationType == typeof(global::Monitor.DomainService.Validators.SaveAlertRecipientRequestValidator));
        }
    }
}
