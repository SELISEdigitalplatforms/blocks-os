// Moved from import/blocks-monitor/server/XUnitTest/Monitor/UptimeReportTests.cs (class MonitorControllerExportTests) (cut-off a01fd4f6); namespaces renamed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Api.Controllers.Monitor;
using Blocks.Genesis.Entities.Monitor;
using ClosedXML.Excel;
using Monitor.DomainService.Monitor.MonitorIncidentService;
using Monitor.DomainService.Monitor.Reports;
using Monitor.DomainService.Monitor.Services;
using Monitor.DomainService.Shared.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;

namespace Api.Tests.Monitor.Controllers
{
    public class MonitorControllerExportTests
    {
        private static MonitorController Sut() => new(
            new Mock<IMonitorConfigurationService>().Object, new Mock<IMonitorPingService>().Object,
            new Mock<IMonitorConfigurationRepoService>().Object, new Mock<IMonitorIncidentService>().Object,
            new Mock<ReleaseDriver.IReleaseDriverService>().Object, new Mock<IConfiguration>().Object,
            new Mock<ILogger<MonitorController>>().Object);

        private static Mock<IUptimeReportService> Service(UptimeReportResult result)
        {
            var mock = new Mock<IUptimeReportService>();
            mock.Setup(s => s.ExportAsync(It.IsAny<UptimeReportQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(result);
            return mock;
        }

        [Fact]
        public async Task Xlsx_IsSentAsOctetStream_SoTheUiClientReturnsABlob()
        {
            var service = Service(UptimeReportResult.Ok(new UptimeReportFile(new byte[] { 1 }, UptimeReportService.XlsxContentType, "r.xlsx")));

            var result = await Sut().ExportUptimeReport(new UptimeReportQuery(), service.Object, CancellationToken.None);

            var file = result.Should().BeOfType<FileContentResult>().Subject;
            file.ContentType.Should().Be("application/octet-stream");
            file.FileDownloadName.Should().Be("r.xlsx");
        }

        [Fact]
        public async Task Pdf_KeepsItsContentType()
        {
            var service = Service(UptimeReportResult.Ok(new UptimeReportFile(new byte[] { 1 }, "application/pdf", "r.pdf")));

            var result = await Sut().ExportUptimeReport(new UptimeReportQuery(), service.Object, CancellationToken.None);

            result.Should().BeOfType<FileContentResult>().Which.ContentType.Should().Be("application/pdf");
        }

        [Fact]
        public async Task Invalid_IsBadRequest_AndMissing_IsNotFound()
        {
            var bad = await Sut().ExportUptimeReport(new UptimeReportQuery(), Service(UptimeReportResult.Invalid("nope")).Object, CancellationToken.None);
            bad.Should().BeOfType<BadRequestObjectResult>().Which.Value.As<BaseApiResponse>().Message.Should().Be("nope");

            var missing = await Sut().ExportUptimeReport(new UptimeReportQuery(), Service(UptimeReportResult.Missing("gone")).Object, CancellationToken.None);
            missing.Should().BeOfType<NotFoundObjectResult>();
        }
    }
}
