using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using Microsoft.Extensions.Logging;
using System.Runtime.ExceptionServices;


namespace Localization.Worker.Consumers
{
    public partial class GenerateUilmFilesConsumer : IConsumer<GenerateUilmFilesEvent>
    {
        private readonly IKeyManagementService _keyManagementService;
        private readonly IWebHookService _webHookService;
        private readonly IActionPublisher _actionPublisher;
        private readonly ILogger<GenerateUilmFilesConsumer> _logger;

        public GenerateUilmFilesConsumer(
            IKeyManagementService keyManagementService,
            IWebHookService webHookService,
            IActionPublisher actionPublisher,
            ILogger<GenerateUilmFilesConsumer> logger)
        {
            _actionPublisher = actionPublisher;
            _keyManagementService = keyManagementService;
            _webHookService = webHookService;
            _logger = logger;
        }

        public async Task Consume(GenerateUilmFilesEvent context)
        {
            var isSuccess = false;
            ExceptionDispatchInfo? generationError = null;
            try
            {
                isSuccess = await _keyManagementService.GenerateAsync(context);
            }
#pragma warning disable CA1031 // The error is rethrown after the webhook and the action report the failure.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogGenerationFailed(_logger, ex, context.Guid, context.ProjectKey, context.ModuleId);
                generationError = ExceptionDispatchInfo.Capture(ex);
            }

            // Each step runs on its own, so a failing webhook never hides the action event, and vice versa.
            try
            {
                // The webhook body keeps exactly its original fields; ForceUpload is internal to the publish.
                await _webHookService.CallWebhook(
                        new
                        {
                            GenerateUilmFilesEvent = new
                            {
                                context.Guid,
                                context.ModuleId,
                                context.ProjectKey
                            }
                        }
                );
            }
#pragma warning disable CA1031 // C6: a failing webhook never stops the action event.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogWebhookFailed(_logger, ex, context.Guid, context.ProjectKey);
            }

            try
            {
                await _actionPublisher.PublishAsync("localization.files.generated", new
                {
                    generationId = context.Guid,
                    moduleId = context.ModuleId,
                    projectKey = context.ProjectKey,
                    isSuccess
                });
            }
#pragma warning disable CA1031 // C7: the files and the history row are already written; the failure is logged.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogActionFailed(_logger, ex, context.Guid, context.ProjectKey);
            }

            generationError?.Throw();
        }

        [LoggerMessage(Level = LogLevel.Error, Message = "Language file generation {Guid} failed for ProjectKey={ProjectKey}, ModuleId={ModuleId}")]
        private static partial void LogGenerationFailed(ILogger logger, Exception exception, string? guid, string? projectKey, string? moduleId);

        [LoggerMessage(Level = LogLevel.Error, Message = "Language file generation {Guid}: the webhook call failed for ProjectKey={ProjectKey}")]
        private static partial void LogWebhookFailed(ILogger logger, Exception exception, string? guid, string? projectKey);

        [LoggerMessage(Level = LogLevel.Error, Message = "Language file generation {Guid}: publishing localization.files.generated failed for ProjectKey={ProjectKey}")]
        private static partial void LogActionFailed(ILogger logger, Exception exception, string? guid, string? projectKey);
    }
}
