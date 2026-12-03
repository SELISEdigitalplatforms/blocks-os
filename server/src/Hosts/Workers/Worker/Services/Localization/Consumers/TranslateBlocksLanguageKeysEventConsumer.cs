using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Events;
using Microsoft.Extensions.Logging;


namespace Localization.Worker.Consumers
{
    /// <summary>
    /// Runs one bulk Translate Keys batch and sends the completion notification (for a split request, once, from the
    /// delivery that completes it). The consumer never rethrows: Genesis drops a message whose consumer throws (no
    /// retry), so a throw would only lose the notification.
    /// </summary>
    public class TranslateBlocksLanguageKeysEventConsumer : IConsumer<TranslateBlocksLanguageKeysEvent>
    {
        private readonly IKeyManagementService _keyManagementService;
        private readonly ILogger<TranslateBlocksLanguageKeysEventConsumer> _logger;

        public TranslateBlocksLanguageKeysEventConsumer(IKeyManagementService keyManagementService, ILogger<TranslateBlocksLanguageKeysEventConsumer> logger)
        {
            _keyManagementService = keyManagementService;
            _logger = logger;
        }

        public async Task Consume(TranslateBlocksLanguageKeysEvent @event)
        {
            TranslationRunResult result;
            try
            {
                result = await _keyManagementService.TranslateBlocksLanguageKeys(@event) ?? TranslationRunResult.Failed();
            }
            catch (Exception ex)
            {
                LogFailure("job", @event, ex);
                result = TranslationRunResult.Failed();
            }

            if (@event.BatchCount > 1)
            {
                // A split request notifies once, when its last batch finishes, with the totals of every batch.
                try
                {
                    var allBatches = await _keyManagementService.CompleteTranslateBlocksLanguageKeysBatchAsync(@event, result);
                    if (allBatches == null) return;
                    result = allBatches;
                }
                catch (Exception ex)
                {
                    // Without the batch bookkeeping, notifying with this batch's result beats never notifying.
                    LogFailure("batch completion", @event, ex);
                }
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
                LogFailure("notification", @event, ex);
            }
        }

        private void LogFailure(string step, TranslateBlocksLanguageKeysEvent @event, Exception ex)
        {
            // The exception message can carry key text, so only its type is logged.
            _logger.LogError("Translate Keys {Step} failed. CorrelationId: {CorrelationId}, ProjectKey: {ProjectKey}, OperationId: {OperationId}, ExceptionType: {ExceptionType}",
                step, @event.MessageCoRelationId, @event.ProjectKey, @event.OperationId, ex.GetType().FullName);
        }
    }
}
