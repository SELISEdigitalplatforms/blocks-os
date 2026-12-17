using System.Threading;
using Api.Controllers.Os;
using Blocks.Lmt.Models.ColdRestore;
using Blocks.Lmt.Services.ColdRestore;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace Api.Tests.Os.Controllers
{
    public class LogAndTraceRestoreControllerTests
    {
        private readonly Mock<ILogTraceRestoreService> _restoreService = new();
        private readonly Mock<IArchiveRestoreService> _archiveRestoreService = new();

        private LogAndTraceRestoreController Controller() => new(_restoreService.Object, _archiveRestoreService.Object);

        // The parquet download ships the archived files as stored, so the session ids the other read paths mask
        // would leave unmasked. It answers 403 and never builds the file.
        [Fact]
        public void DownloadParquet_IsDisabled()
        {
            var result = Controller().DownloadParquet();

            result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
            _restoreService.Verify(
                s => s.BuildParquetDownloadAsync(It.IsAny<DownloadColdRestoreParquetRequest>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }
    }
}
