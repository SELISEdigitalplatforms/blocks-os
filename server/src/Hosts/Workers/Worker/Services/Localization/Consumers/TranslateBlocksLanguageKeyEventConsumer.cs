using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Events;
using Microsoft.Extensions.Logging;


namespace Localization.Worker.Consumers
{
    /// <summary>
    /// Runs Translate Key and always sends its completion notification, failed runs included. The consumer never
    /// rethrows: Genesis drops a message whose consumer throws (no retry), so a throw would only lose the notification.
    /// </summary>
    public class TranslateBlocksLanguageKeyEventConsumer : IConsumer<TranslateBlocksLanguageKeyEvent>
    {
        private readonly IKeyManagementService _keyManagementService;
        private readonly ILogger<TranslateBlocksLanguageKeyEventConsumer> _logger;

        public TranslateBlocksLanguageKeyEventConsumer(IKeyManagementService keyManagementService, ILogger<TranslateBlocksLanguageKeyEventConsumer> logger)
        {
            _keyManagementService = keyManagementService;
            _logger = logger;
        }

        public async Task Consume(TranslateBlocksLanguageKeyEvent @event)
        {
            TranslationRunResult result;
            try
            {
                result = await _keyManagementService.TranslateBlocksLanguageKey(@event) ?? TranslationRunResult.Failed();
            }
            catch (Exception ex)
            {
                // The exception message can carry key text, so only its type is logged.
                _logger.LogError("Translate Key failed. CorrelationId: {CorrelationId}, ProjectKey: {ProjectKey}, ExceptionType: {ExceptionType}", // NOSONAR S6667 — type only: the exception message can carry key text
                    @event.MessageCoRelationId, @event.ProjectKey, ex.GetType().FullName);
                result = TranslationRunResult.Failed();
            }

            try
            {
                await _keyManagementService.PublishTranslateBlocksLanguageKeyNotification(
                        response: result.Succeeded,
                        messageCoRelationId: @event.MessageCoRelationId,
                        skippedCount: result.SkippedCount,
                        notTranslatedCount: result.NotTranslatedCount
                        );
            }
            catch (Exception ex)
            {
                _logger.LogError("Translate Key notification failed. CorrelationId: {CorrelationId}, ProjectKey: {ProjectKey}, ExceptionType: {ExceptionType}", // NOSONAR S6667 — type only
                    @event.MessageCoRelationId, @event.ProjectKey, ex.GetType().FullName);
            }
        }
    }
}
