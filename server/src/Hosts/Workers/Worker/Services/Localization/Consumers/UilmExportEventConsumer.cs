using System.Runtime.ExceptionServices;
using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Events;
using Microsoft.Extensions.Logging;


namespace Localization.Worker.Consumers
{
    public class UilmExportEventConsumer : IConsumer<UilmExportEvent>
    {
        private readonly IKeyManagementService _keyManagementService;
        private readonly ILogger<UilmExportEventConsumer> _logger;

        private static readonly Action<ILogger, string?, string?, Exception?> _logExportFailed = LoggerMessage.Define<string?, string?>(
            LogLevel.Error, default, "Export failed. FileId: {FileId}, CorrelationId: {CorrelationId}");

        private static readonly Action<ILogger, string?, string?, bool, Exception?> _logNotificationFailed = LoggerMessage.Define<string?, string?, bool>(
            LogLevel.Error, default, "Could not send the export notification. FileId: {FileId}, CorrelationId: {CorrelationId}, IsSuccess: {IsSuccess}");

        public UilmExportEventConsumer(IKeyManagementService keyManagementService, ILogger<UilmExportEventConsumer> logger)
        {
            _keyManagementService = keyManagementService;
            _logger = logger;
        }

        /// <summary>
        /// Every export ends with exactly one notification, so the console never waits forever. A throw is
        /// reported as a failed export and then rethrown; the dispatcher logs it and does not redeliver.
        /// </summary>
        public async Task Consume(UilmExportEvent @event)
        {
            bool isSuccess;
            ExceptionDispatchInfo? failure = null;
            try
            {
                isSuccess = await _keyManagementService.ExportUilmFile(@event);
            }
#pragma warning disable CA1031 // any failure is reported to the console as a failed export, then rethrown.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logExportFailed(_logger, @event.FileId, @event.MessageCoRelationId, ex);
                isSuccess = false;
                failure = ExceptionDispatchInfo.Capture(ex);
            }

            try
            {
                await _keyManagementService.PublishUilmExportNotification(
                        response: isSuccess,
                        fileId: @event.FileId,
                        messageCoRelationId: @event.MessageCoRelationId,
                        tenantId: @event.CallerTenantId);
            }
#pragma warning disable CA1031 // C2: a failed notification is logged, never sent twice.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logNotificationFailed(_logger, @event.FileId, @event.MessageCoRelationId, isSuccess, ex);
            }

            failure?.Throw();
        }
    }
}
