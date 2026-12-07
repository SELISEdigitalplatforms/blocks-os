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
        /// Every export ends with exactly one notification, so the console never waits forever; a redelivered export
        /// that already finished sends none. An unexpected failure is reported as a failed export and then rethrown;
        /// the dispatcher logs it and does not redeliver. Expected failures (a reason code) are not rethrown.
        /// </summary>
        public async Task Consume(UilmExportEvent @event)
        {
            UilmExportOutcome outcome;
            ExceptionDispatchInfo? failure = null;
            try
            {
                outcome = await _keyManagementService.RunUilmExportAsync(@event);
                if (outcome.Unexpected is not null)
                {
                    failure = ExceptionDispatchInfo.Capture(outcome.Unexpected);
                }
            }
#pragma warning disable CA1031 // any failure is reported to the console as a failed export, then rethrown.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logExportFailed(_logger, @event.FileId, @event.MessageCoRelationId, ex);
                outcome = new UilmExportOutcome
                {
                    FileId = @event.FileId,
                    FileName = @event.FileName,
                    MessageCoRelationId = @event.MessageCoRelationId,
                    Status = UilmExportStatus.Failed,
                    ErrorCode = UilmExportErrorCodes.InternalError,
                    ErrorMessage = UilmExportErrorCodes.MessageFor(UilmExportErrorCodes.InternalError),
                };
                failure = ExceptionDispatchInfo.Capture(ex);
            }

            if (outcome.ShouldNotify)
            {
                try
                {
                    await _keyManagementService.PublishUilmExportNotification(outcome);
                }
#pragma warning disable CA1031 // C2: a failed notification is logged, never sent twice.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    _logNotificationFailed(_logger, @event.FileId, @event.MessageCoRelationId, outcome.IsSuccess, ex);
                }
            }

            failure?.Throw();
        }
    }
}
