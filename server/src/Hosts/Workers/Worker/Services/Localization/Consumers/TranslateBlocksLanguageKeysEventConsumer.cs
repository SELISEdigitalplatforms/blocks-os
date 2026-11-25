using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Events;


namespace Localization.Worker.Consumers
{
    public class TranslateBlocksLanguageKeysEventConsumer : IConsumer<TranslateBlocksLanguageKeysEvent>
    {
        private readonly IKeyManagementService _keyManagementService;

        public TranslateBlocksLanguageKeysEventConsumer(IKeyManagementService keyManagementService)
        {
            _keyManagementService = keyManagementService;
        }

        public async Task Consume(TranslateBlocksLanguageKeysEvent @event)
        {
            var result = await _keyManagementService.TranslateBlocksLanguageKeys(@event);
            if (@event.BatchCount > 1)
            {
                // A split request notifies once, when its last batch finishes, with the totals of every batch.
                var allBatches = await _keyManagementService.CompleteTranslateBlocksLanguageKeysBatchAsync(@event, result);
                if (allBatches == null) return;
                result = allBatches;
            }
            await _keyManagementService.PublishTranslateBlocksLanguageKeyNotification(
                    response: result.Succeeded,
                    messageCoRelationId: @event.MessageCoRelationId,
                    skippedCount: result.SkippedCount,
                    notTranslatedCount: result.NotTranslatedCount
                    );
        }
    }
}
