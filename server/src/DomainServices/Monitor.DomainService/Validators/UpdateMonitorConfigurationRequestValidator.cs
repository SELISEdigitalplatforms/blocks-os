using Blocks.Genesis.Entities.Monitor;
using FluentValidation;
using Monitor.DomainService.Monitor.Models;
using Monitor.DomainService.Monitor.Services;
using Monitor.DomainService.Shared.Utilities;
using System.Net;

namespace Monitor.DomainService.Validators
{
    public class UpdateMonitorConfigurationRequestValidator : AbstractValidator<UpdateMonitorConfigurationRequest>
    {
        private readonly IMonitorConfigurationRepoService _monitorConfigurationRepoService;
        private readonly IMonitorOutboundGuard _outboundGuard;

        public UpdateMonitorConfigurationRequestValidator(
            IMonitorConfigurationRepoService monitorConfigurationRepoService,
            IMonitorOutboundGuard outboundGuard)
        {
            _monitorConfigurationRepoService = monitorConfigurationRepoService;
            _outboundGuard = outboundGuard;

            RuleFor(x => x.ItemId)
                .NotEmpty().WithMessage("ItemId is required for update.");

            RuleFor(x => x.Url)
                .Cascade(CascadeMode.Stop)
                .NotEmpty().WithMessage("URL is required.")
                .Must(IsValidUrl).WithMessage("URL is not valid or unreachable.")
                .MustAsync(BeUniqueUrlForUpdate).WithMessage("A monitor with this URL already exists.")
                .MustAsync(BePublicUnlessUnchangedAsync).WithMessage(MonitorUrlMessages.NotPublic)
                .When(x => !string.IsNullOrWhiteSpace(x.Url));
        }

        private static bool IsValidUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uriResult))
                return false;

            if (uriResult.Scheme != Uri.UriSchemeHttp && uriResult.Scheme != Uri.UriSchemeHttps)
                return false;
            return true;
        }

        private async Task<bool> BeUniqueUrlForUpdate(UpdateMonitorConfigurationRequest request, string url, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(url))
                return true;

            var existing = await _monitorConfigurationRepoService.GetByUrlAsync(url);

            if (existing == null)
                return true;

            return existing.ItemId == request.ItemId;
        }

        /// <summary>
        /// The edit form always sends the URL. An unchanged one is not checked again, so a monitor whose site is down
        /// (DNS included) stays editable; the check client refuses a non-public address either way.
        /// </summary>
        private async Task<bool> BePublicUnlessUnchangedAsync(UpdateMonitorConfigurationRequest request, string? url, CancellationToken token)
        {
            var current = string.IsNullOrWhiteSpace(request.ItemId)
                ? null
                : await _monitorConfigurationRepoService.GetConfigurationAsync(request.ItemId).ConfigureAwait(false);
            return string.Equals(current?.Url, url, StringComparison.Ordinal)
                || await _outboundGuard.IsPublicDomainUrlAsync(url, token).ConfigureAwait(false);
        }
    }
}
