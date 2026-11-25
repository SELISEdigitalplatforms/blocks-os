using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using Microsoft.Extensions.Logging;


namespace Localization.Worker.Consumers
{
    /// <summary>
    /// Runs Translate All and always reports how it ended: the notification, the
    /// <c>localization.translation.completed</c> action and the webhook are sent for every run, failed ones
    /// included. The consumer never rethrows: Genesis drops a message whose consumer throws (no retry), so a
    /// throw would only lose the completion signals.
    /// </summary>
    public class TranslateAllEventConsumer : IConsumer<TranslateAllEvent>
    {
        private readonly IKeyManagementService _keyManagementService;
        private readonly IWebHookService _webHookService;
        private readonly IActionPublisher _actionPublisher;
        private readonly ILogger<TranslateAllEventConsumer> _logger;

        public TranslateAllEventConsumer(IKeyManagementService keyManagementService, IWebHookService webHookService, IActionPublisher actionPublisher,
            ILogger<TranslateAllEventConsumer> logger)
        {
            _actionPublisher = actionPublisher;
            _keyManagementService = keyManagementService;
            _webHookService = webHookService;
            _logger = logger;
        }

        public async Task Consume(TranslateAllEvent @event)
        {
            TranslationRunResult result;
            try
            {
                result = await _keyManagementService.ChangeAll(@event) ?? TranslationRunResult.Failed();
            }
            catch (Exception ex)
            {
                // The exception message can carry key text (e.g. a duplicate-key error), so only its type is logged.
                _logger.LogError("Translate All failed. CorrelationId: {CorrelationId}, ProjectKey: {ProjectKey}, ModuleId: {ModuleId}, ExceptionType: {ExceptionType}, StackTrace: {StackTrace}",
                    @event.MessageCoRelationId, @event.ProjectKey, @event.ModuleId, ex.GetType().FullName, ex.StackTrace);
                result = TranslationRunResult.Failed();
            }

            // Each signal is sent even when the one before it failed. The action goes before the webhook, which
            // can block for its retries and timeouts.
            try
            {
                await _keyManagementService.PublishTranslateAllNotification(
                        response: result.Succeeded,
                        messageCoRelationId: @event.MessageCoRelationId,
                        skippedCount: result.SkippedCount,
                        notTranslatedCount: result.NotTranslatedCount
                        );
            }
            catch (Exception ex)
            {
                LogSignalFailure("notification", @event, ex);
            }

            try
            {
                await _actionPublisher.PublishAsync("localization.translation.completed", new
                {
                    moduleId = @event.ModuleId,
                    projectKey = @event.ProjectKey,
                    // The language the job translated from (the tenant default), not the one the client sent.
                    defaultLanguage = result.SourceLanguage ?? @event.DefaultLanguage,
                    isSuccess = result.Succeeded,
                    skippedCount = result.SkippedCount
                });
            }
            catch (Exception ex)
            {
                LogSignalFailure("action", @event, ex);
            }

            try
            {
                await _webHookService.CallWebhook(
                        new
                        {
                            TranslateAllEvent = @event,
                            Response = result.Succeeded
                        }
                        );
            }
            catch (Exception ex)
            {
                LogSignalFailure("webhook", @event, ex);
            }
        }

        private void LogSignalFailure(string signal, TranslateAllEvent @event, Exception ex)
        {
            _logger.LogError(ex, "Translate All {Signal} failed. CorrelationId: {CorrelationId}, ProjectKey: {ProjectKey}, ModuleId: {ModuleId}",
                signal, @event.MessageCoRelationId, @event.ProjectKey, @event.ModuleId);
        }
    }
}
