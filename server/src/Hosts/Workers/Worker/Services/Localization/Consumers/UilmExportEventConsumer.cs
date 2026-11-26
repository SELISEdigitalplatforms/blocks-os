using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Events;


namespace Localization.Worker.Consumers
{
    public class UilmExportEventConsumer : IConsumer<UilmExportEvent>
    {
        private readonly IKeyManagementService _keyManagementService;

        public UilmExportEventConsumer(IKeyManagementService keyManagementService)
        {
            _keyManagementService = keyManagementService;
        }
        public async Task Consume(UilmExportEvent @event)
        {
            var isSuccess = await _keyManagementService.ExportUilmFile(@event);

            await _keyManagementService.PublishUilmExportNotification(
                    response: isSuccess,
                    fileId: @event.FileId,
                    messageCoRelationId: @event.MessageCoRelationId,
                    tenantId: @event.CallerTenantId);
        }
    }
}