using System.Threading.Tasks;
using Blocks.Lmt.Repositories.LogTraceBackup;
using Blocks.Lmt.Repositories.Logs;
using Blocks.Lmt.Repositories.Shared;
using Blocks.Lmt.Repositories.Trace;
using Blocks.Lmt.Services.ArchiveAndDelete;
using Blocks.Lmt.Utilities;
using Microsoft.Extensions.Logging;
using Moq;

namespace Shared.Tests.Lmt.Services
{
    public class ArchiveServiceTests
    {
        private readonly Mock<ILogger<ArchiveService>> _logger = new();
        private readonly Mock<ILogRepository> _logRepository = new();
        private readonly Mock<ITraceRepository> _traceRepository = new();
        private readonly Mock<ILogTraceBackupRepository> _backupRepository = new();
        private readonly Mock<IBlobStorage> _blobStorage = new();
        private readonly Mock<ILmtArchiveRestoreConfigurationRepository> _configRepository = new();

        private ArchiveService Service() => new(
            _logger.Object,
            _logRepository.Object,
            _traceRepository.Object,
            _backupRepository.Object,
            _blobStorage.Object,
            _configRepository.Object);

        [Fact]
        public async Task DeleteMiscellaneousLog_DeletesBothTraceAndLogMiscellaneousCollections()
        {
            _traceRepository
                .Setup(r => r.DeleteMiscellaneousTracesCollectionAsync(Constants.MiscellaneousCollectionName))
                .Returns(Task.CompletedTask);
            _logRepository
                .Setup(r => r.DeleteMiscellaneousLogsCollectionAsync(Constants.MiscellaneousCollectionName))
                .Returns(Task.CompletedTask);

            await Service().DeleteMiscellaneousLog();

            _traceRepository.Verify(r => r.DeleteMiscellaneousTracesCollectionAsync(Constants.MiscellaneousCollectionName), Times.Once);
            _logRepository.Verify(r => r.DeleteMiscellaneousLogsCollectionAsync(Constants.MiscellaneousCollectionName), Times.Once);
        }
    }
}
