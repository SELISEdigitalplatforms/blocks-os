using Blocks.Genesis;
using Blocks.Lmt.Models.ColdRestore;
using Blocks.Lmt.Services.ColdRestore;
using Microsoft.Extensions.Logging;

namespace Lmt.ArchiveRestore.Worker.Consumers.ColdRestore
{
    public class ColdRestoreConsumer : IConsumer<ColdRestoreMessage>
    {
        private readonly ILogTraceRestoreService _logTraceRestoreService;
        private readonly ILogger<ColdRestoreConsumer> _logger;

        public ColdRestoreConsumer(ILogTraceRestoreService logTraceRestoreService, ILogger<ColdRestoreConsumer> logger)
        {
            _logTraceRestoreService = logTraceRestoreService;
            _logger = logger;
        }

        public async Task Consume(ColdRestoreMessage message)
        {
            _logger.LogInformation(
                "ColdRestoreConsumer received restore message for RequestId {RequestId}",
                message.RequestId);

            await _logTraceRestoreService.ProcessRestoreAsync(message);
        }
    }
}
