using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Events;


namespace Localization.Worker.Consumers
{
    public class TranslateBlocksLanguageKeyEventConsumer : IConsumer<TranslateBlocksLanguageKeyEvent>
    {
        private readonly IKeyManagementService _keyManagementService;

        public TranslateBlocksLanguageKeyEventConsumer(IKeyManagementService keyManagementService)
        {
            _keyManagementService = keyManagementService;
        }

        public async Task Consume(TranslateBlocksLanguageKeyEvent @event)
        {
            var result = await _keyManagementService.TranslateBlocksLanguageKey(@event);
            await _keyManagementService.PublishTranslateBlocksLanguageKeyNotification(
                    response: result.Succeeded,
                    messageCoRelationId: @event.MessageCoRelationId,
                    skippedCount: result.SkippedCount,
                    notTranslatedCount: result.NotTranslatedCount
                    );
        }
    }
}