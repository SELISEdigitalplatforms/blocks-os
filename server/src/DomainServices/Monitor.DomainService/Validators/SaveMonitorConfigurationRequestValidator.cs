using FluentValidation;
using System.Net;
using Monitor.DomainService.Monitor.Models;
using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Monitor.Services;
using Monitor.DomainService.Shared.Utilities;


namespace Monitor.DomainService.Validators
{
    public class SaveMonitorConfigurationRequestValidator : AbstractValidator<SaveMonitorConfigurationRequest>
    {
        private readonly IMonitorConfigurationRepoService _monitorConfigurationRepoService;

        public SaveMonitorConfigurationRequestValidator(
            IMonitorConfigurationRepoService monitorConfigurationRepoService,
            IMonitorOutboundGuard outboundGuard)
        {
            _monitorConfigurationRepoService = monitorConfigurationRepoService;
            ClassLevelCascadeMode = CascadeMode.Stop;
            RuleLevelCascadeMode = CascadeMode.Stop;

            RuleFor(x => x.ProjectKey)
                .NotEmpty().WithMessage("ProjectKey is required.")
                .MustAsync(HaveLessThanMaxMonitors).WithMessage("You cannot have more than 30 monitors for this project.");


            RuleFor(x => x.Name)
                .NotEmpty().WithMessage("Monitor name is required.");

            RuleFor(x => x.Url)
                .NotEmpty().WithMessage("URL is required.")
                .Must(IsValidUrl).WithMessage("URL is not valid or unreachable.")
                .MustAsync(BeUniqueUrl).WithMessage("A monitor with this URL already exists.")
                .MustAsync((url, token) => outboundGuard.IsPublicDomainUrlAsync(url, token)).WithMessage(MonitorUrlMessages.NotPublic);
        }

        private static bool IsValidUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uriResult))
                return false;

            if (uriResult.Scheme != Uri.UriSchemeHttp && uriResult.Scheme != Uri.UriSchemeHttps)
                return false;

            return true;
        }

        private async Task<bool> HaveLessThanMaxMonitors(string projectKey, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(projectKey))
                return true;

            var monitors = await _monitorConfigurationRepoService.GetConfigurationListByTenantIdAsync(projectKey);
            return monitors.Count < 30;
        }

        private async Task<bool> BeUniqueUrl(SaveMonitorConfigurationRequest request, string url, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(url))
                return true;
            var existing = await _monitorConfigurationRepoService.GetByUrlAsync(url);
            return existing == null;
        }
    }
}
