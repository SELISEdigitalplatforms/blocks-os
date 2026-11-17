using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Events;

namespace Localization.Worker.Consumers
{
    public class RecheckGlossaryViolationsEventConsumer : IConsumer<RecheckGlossaryViolationsEvent>
    {
        private readonly IGlossaryRecheckService _recheckService;

        public RecheckGlossaryViolationsEventConsumer(IGlossaryRecheckService recheckService)
        {
            _recheckService = recheckService;
        }

        public async Task Consume(RecheckGlossaryViolationsEvent @event)
        {
            await _recheckService.RecheckAsync(@event);
        }
    }
}
