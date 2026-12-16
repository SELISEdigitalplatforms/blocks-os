using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Utilities;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;


namespace Localization.Worker.Consumers
{
    public class EuroLMEnvironmentDataMigrationEventConsumer : IConsumer<EnvironmentDataMigrationEvent>
    {
        private readonly IKeyManagementService _keyManagementService;
        private readonly IEnvironmentDataMigrationRepository _migrationRepository;
        private readonly ILogger<EuroLMEnvironmentDataMigrationEventConsumer> _logger;
        private readonly IMessageClient _messageClient;
        private readonly EnvironmentDataCopier _copier;

        public EuroLMEnvironmentDataMigrationEventConsumer(
            IKeyManagementService keyManagementService,
            IEnvironmentDataMigrationRepository migrationRepository,
            ILogger<EuroLMEnvironmentDataMigrationEventConsumer> logger,
            IMessageClient messageClient,
            ILocalizationUniquenessRepository uniquenessRepository)
        {
            _keyManagementService = keyManagementService;
            _migrationRepository = migrationRepository;
            _logger = logger;
            _messageClient = messageClient;
            _copier = new EnvironmentDataCopier(keyManagementService, migrationRepository, uniquenessRepository, logger);
        }

        public async Task Consume(EnvironmentDataMigrationEvent @event)
        {
            _logger.LogInformation("Starting environment data migration from {ProjectKey} to {TargetedProjectKey}. OverwriteExisting: {ShouldOverwrite}",
                @event.ProjectKey, @event.TargetedProjectKey, @event.ShouldOverWriteExistingData);

            try
            {
                // Unique indexes, then modules, then keys (EnvironmentDataCopier).
                await _copier.CopyAsync(@event.ProjectKey, @event.TargetedProjectKey, @event.ShouldOverWriteExistingData).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Only the data copy decides failure. The rethrown error is logged by the global handler.
                await ReportOutcomeAsync(@event, isSuccess: false, errorMessage: ex.Message).ConfigureAwait(false);
                throw;
            }

            _logger.LogInformation("Environment data migration completed successfully from {ProjectKey} to {TargetedProjectKey}",
                @event.ProjectKey, @event.TargetedProjectKey);

            // The data is already copied: a failing report must not turn this run into a failed migration.
            // Success is reported like failure: the notification always, tracker steps only with a TrackerId.
            await ReportOutcomeAsync(@event, isSuccess: true, errorMessage: null).ConfigureAwait(false);
        }

        // Each report step runs on its own, so one failing step never hides the others or the original error.
        private async Task ReportOutcomeAsync(EnvironmentDataMigrationEvent @event, bool isSuccess, string? errorMessage)
        {
            var trackerId = @event.TrackerId;

            if (!string.IsNullOrEmpty(trackerId))
            {
                var status = new ServiceMigrationStatus
                {
                    IsCompleted = isSuccess,
                    CompletedAt = isSuccess ? DateTime.UtcNow : null,
                    ErrorMessage = errorMessage
                };
                await TryReportStepAsync("tracker update", trackerId, () => _migrationRepository.UpdateMigrationTrackerAsync(trackerId, status)).ConfigureAwait(false);
                await TryReportStepAsync("completion event", trackerId, () => NotifyMigrationCompletion(trackerId, isSuccess, errorMessage)).ConfigureAwait(false);
            }

            await TryReportStepAsync("notification", trackerId, () => _keyManagementService.PublishEnvironmentDataMigrationNotification(
                response: isSuccess,
                messageCoRelationId: trackerId,
                projectKey: @event.ProjectKey,
                targetedProjectKey: @event.TargetedProjectKey)).ConfigureAwait(false);
        }

        private async Task TryReportStepAsync(string step, string? trackerId, Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Migration report step {Step} failed for tracker {TrackerId}", step, trackerId);
            }
        }

        private async Task NotifyMigrationCompletion(string trackerId, bool isSuccess, string? errorMessage = null)
        {
            var completionEvent = new MigrationCompletionEvent
            {
                TrackerId = trackerId,
                ServiceName = "Language",
                IsSuccess = isSuccess,
                ErrorMessage = errorMessage
            };

            await _messageClient.SendToMassConsumerAsync(new ConsumerMessage<MigrationCompletionEvent>
            {
                ConsumerName = Constants.MigrationCompletionTopic,
                Payload = completionEvent
            }).ConfigureAwait(false);
        }
    }
}
