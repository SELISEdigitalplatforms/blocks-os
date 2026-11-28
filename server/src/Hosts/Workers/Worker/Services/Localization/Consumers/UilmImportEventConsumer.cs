using System.Runtime.ExceptionServices;
using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using Microsoft.Extensions.Logging;


namespace Localization.Worker.Consumers
{

    public class UilmImportEventConsumer : IConsumer<UilmImportEvent>
    {
        private readonly IKeyManagementService _keyManagementService;
        private readonly IWebHookService _webHookService;
        private readonly ILocalizationUniquenessRepository _uniquenessRepository;
        private readonly ILogger<UilmImportEventConsumer> _logger;
        private readonly IActionPublisher _actionPublisher;

        private static readonly Action<ILogger, string?, Exception?> _logWebhookNotDelivered = LoggerMessage.Define<string?>(
            LogLevel.Warning, default, "The import webhook was not delivered. FileId: {FileId}");

        private static readonly Action<ILogger, string?, string?, Exception?> _logImportFailed = LoggerMessage.Define<string?, string?>(
            LogLevel.Error, default, "Import failed. FileId: {FileId}, ProjectKey: {ProjectKey}");

        private static readonly Action<ILogger, string?, bool, Exception?> _logActionNotPublished = LoggerMessage.Define<string?, bool>(
            LogLevel.Error, default, "Could not publish localization.import.completed. FileId: {FileId}, IsSuccess: {IsSuccess}");

        private static readonly Action<ILogger, string?, Exception?> _logWebhookCallFailed = LoggerMessage.Define<string?>(
            LogLevel.Error, default, "The import webhook call failed. FileId: {FileId}");

        public UilmImportEventConsumer(
            IKeyManagementService keyManagementService,
            IWebHookService webHookService,
            ILocalizationUniquenessRepository uniquenessRepository,
            ILogger<UilmImportEventConsumer> logger,
            IActionPublisher actionPublisher)
        {
            _actionPublisher = actionPublisher;
            _keyManagementService = keyManagementService;
            _webHookService = webHookService;
            _uniquenessRepository = uniquenessRepository;
            _logger = logger;
        }
        /// <summary>
        /// Every import publishes its outcome once. The action goes before the webhook, which can block for its
        /// retries; the webhook stays success-only. A throw is reported as a failed import and then rethrown.
        /// </summary>
        public async Task Consume(UilmImportEvent @event)
        {
            await EnsureUniqueIndexesAsync(@event);

            bool isSuccess;
            ExceptionDispatchInfo? failure = null;
            try
            {
                isSuccess = await _keyManagementService.ImportUilmFile(@event).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // any failure is published as a failed import, then rethrown.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logImportFailed(_logger, @event.FileId, @event.ProjectKey, ex);
                isSuccess = false;
                failure = ExceptionDispatchInfo.Capture(ex);
            }

            try
            {
                await _actionPublisher.PublishAsync("localization.import.completed", new
                {
                    fileId = @event.FileId,
                    projectKey = @event.ProjectKey,
                    isSuccess
                }).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // a failed action is logged; the webhook is still called.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logActionNotPublished(_logger, @event.FileId, isSuccess, ex);
            }

            if (isSuccess)
            {
                try
                {
                    var delivered = await _webHookService.CallWebhook(new { UilmImportEvent = @event, IsSuccess = isSuccess }).ConfigureAwait(false);
                    if (!delivered)
                    {
                        _logWebhookNotDelivered(_logger, @event.FileId, null);
                    }
                }
#pragma warning disable CA1031 // webhook failure never changes the import outcome.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    _logWebhookCallFailed(_logger, @event.FileId, ex);
                }
            }

            failure?.Throw();
        }

        /// <summary>
        /// A clean tenant gets its unique indexes before the import writes keys, so concurrent
        /// imports of the same new key end with one row. Failure here never stops the import.
        /// </summary>
        private async Task EnsureUniqueIndexesAsync(UilmImportEvent @event)
        {
            // The import writes to the tenant in the message context.
            var tenantId = BlocksContext.GetContext()?.TenantId;
            if (string.IsNullOrWhiteSpace(tenantId))
            {
                tenantId = @event.ProjectKey;
            }
            if (string.IsNullOrWhiteSpace(tenantId))
            {
                return;
            }

            try
            {
                await _uniquenessRepository.EnsureUniqueIndexesAsync(tenantId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not ensure unique indexes for tenant {TenantId}; continuing the import", tenantId);
            }
        }
    }
}
