using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using Blocks.Lmt.Models.ColdRestore;
using Blocks.Lmt.Models.Logs;
using Blocks.Lmt.Models.Shared;
using Blocks.Lmt.Models.Trace;
using Blocks.Lmt.Repositories.ColdRestore;
using Blocks.Lmt.Repositories.Shared;
using Blocks.Lmt.Services.ArchiveAndDelete;
using Blocks.Lmt.Services.ColdRestore;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Blocks.TestSupport;

namespace Shared.Tests.Lmt.Services
{
    public class LogTraceRestoreServiceTests : IDisposable
    {
        public void Dispose() => TestBlocksContext.Clear();

        private readonly Mock<ILogger<LogTraceRestoreService>> _logger = new();
        private readonly Mock<ILogTraceRestoreRepository> _coldRestoreRepository = new();
        private readonly Mock<IMessageClient> _messageClient = new();
        private readonly Mock<ILogTraceRestoreResultRepository> _coldRestoreResultRepository = new();
        private readonly Mock<ILogTraceRestoreParquetReader> _coldRestoreParquetReader = new();
        private readonly Mock<IBlobStorage> _blobStorage = new();
        private readonly Mock<IConfiguration> _configuration = new();
        private readonly Mock<ILmtArchiveRestoreConfigurationRepository> _configRepository = new();
        private readonly MailPreCheckDb _mailDb = new();
        private readonly Mock<IArchiveRestoreRepository> _archiveRestoreRepository = new();
        private readonly Mock<IRestoreUserRepository> _userRepository = new();

        private LogTraceRestoreService Service() => new(
            _logger.Object,
            _coldRestoreRepository.Object,
            _messageClient.Object,
            _coldRestoreResultRepository.Object,
            _coldRestoreParquetReader.Object,
            _blobStorage.Object,
            _configuration.Object,
            _configRepository.Object,
            _mailDb.Object,
            _archiveRestoreRepository.Object,
            _userRepository.Object, new Blocks.TestSupport.PassThroughBlocksDataAccess());

        [Fact]
        public async Task GetStatusAsync_MissingRequestId_Throws()
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                Service().GetStatusAsync(new GetColdRestoreStatusRequest { RequestId = "", SourceType = "Cold" }));
        }

        [Fact]
        public async Task GetStatusAsync_RequestNotFound_ThrowsKeyNotFound()
        {
            _coldRestoreRepository
                .Setup(r => r.GetRequestStatusAsync("req-1", "Cold", It.IsAny<CancellationToken>()))
                .ReturnsAsync((RestoreRequestRecord?)null);

            await Assert.ThrowsAsync<KeyNotFoundException>(() =>
                Service().GetStatusAsync(new GetColdRestoreStatusRequest { RequestId = "req-1", SourceType = "Cold" }));
        }

        [Fact]
        public async Task GetStatusAsync_Found_ReturnsMappedResponse()
        {
            var record = new RestoreRequestRecord
            {
                RequestId = "req-1",
                Status = RestoreRequestStatus.Completed,
                TotalFiles = 10,
                ProcessedFiles = 10,
                FailedFiles = 0
            };

            _coldRestoreRepository
                .Setup(r => r.GetRequestStatusAsync("req-1", "Cold", It.IsAny<CancellationToken>()))
                .ReturnsAsync(record);

            var response = await Service().GetStatusAsync(new GetColdRestoreStatusRequest { RequestId = "req-1", SourceType = "Cold" });

            response.RequestId.Should().Be("req-1");
            response.Status.Should().Be(RestoreRequestStatus.Completed.ToString());
            response.TotalFiles.Should().Be(10);
            response.ProcessedFiles.Should().Be(10);
            response.FailedFiles.Should().Be(0);
        }

        /// <summary>
        /// The Logs page reads cold and archive rows without ever creating the request, so the
        /// status response is the only place it can learn which days it is showing, how many log
        /// rows came back, and when they are discarded.
        /// </summary>
        [Fact]
        public async Task GetStatusAsync_Found_ReturnsTheRestoredWindow()
        {
            var start = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);
            var end = new DateTime(2026, 8, 7, 0, 0, 0, DateTimeKind.Utc);
            var expires = new DateTime(2026, 9, 15, 0, 0, 0, DateTimeKind.Utc);

            _coldRestoreRepository
                .Setup(r => r.GetRequestStatusAsync("req-1", "Cold", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new RestoreRequestRecord
                {
                    RequestId = "req-1",
                    Status = RestoreRequestStatus.Completed,
                    StartDate = start,
                    EndDate = end,
                    ExpireAt = expires,
                    LogRowsRestored = 12480,
                    TraceRowsRestored = 806,
                    SourceType = RestoreSourceType.Cold
                });

            var response = await Service().GetStatusAsync(new GetColdRestoreStatusRequest { RequestId = "req-1", SourceType = "Cold" });

            response.StartDate.Should().Be(start);
            response.EndDate.Should().Be(end);
            response.ExpireAt.Should().Be(expires);
            response.LogRowsRestored.Should().Be(12480);
            response.TraceRowsRestored.Should().Be(806);
            response.SourceType.Should().Be(nameof(RestoreSourceType.Cold));
        }

        [Fact]
        public async Task CheckRequestStatus_ReturnsFalse_WhenAnotherDeliveryAlreadyClaimedTheRequest()
        {
            _coldRestoreRepository
                .Setup(r => r.TryBeginProcessingAsync("req-1", It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            var result = await Service().CheckRequestStatus("req-1");

            result.Should().BeFalse();
            _coldRestoreRepository.Verify(
                r => r.ResetStuckProcessingFilesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task CheckRequestStatus_ClaimsTheRequestAndClearsStuckFiles_WhenItWinsTheTransition()
        {
            _coldRestoreRepository
                .Setup(r => r.TryBeginProcessingAsync("req-1", It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            var result = await Service().CheckRequestStatus("req-1");

            result.Should().BeTrue();
            _coldRestoreRepository.Verify(r => r.ResetStuckProcessingFilesAsync("req-1", It.IsAny<CancellationToken>()), Times.Once);
        }

        /// <summary>
        /// A range the backup never covered plans zero files. That has to reach a terminal status:
        /// leaving it InProgress strands the request forever, because CheckRequestStatus then
        /// refuses to reprocess it and the UI keeps showing a blocking progress overlay.
        /// </summary>
        [Fact]
        public async Task UpdateFileRequestStatus_CompletesTheRequest_WhenTheRangePlannedNoFiles()
        {
            GivenRequest(new RestoreRequestRecord
            {
                RequestId = "req-1",
                TenantId = "tenant-a",
                Status = RestoreRequestStatus.InProgress
            });

            _coldRestoreRepository
                .Setup(r => r.GetFileProgressByRequestIdAsync("req-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);

            GivenCompletionTransitionWon();

            await Service().UpdateFileRequestStatus("req-1");

            _coldRestoreRepository.Verify(
                r => r.TryCompleteRequestAsync("req-1", RestoreRequestStatus.Completed, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        /// <summary>
        /// Three hydration workers can observe the last file finishing at the same moment. Only the
        /// one that actually flips the status may notify, or the user gets an email per worker.
        /// </summary>
        [Fact]
        public async Task UpdateFileRequestStatus_SendsNoNotification_WhenItLosesTheCompletionRace()
        {
            GivenRequest(new RestoreRequestRecord
            {
                RequestId = "req-1",
                TenantId = "tenant-a",
                Status = RestoreRequestStatus.InProgress,
                UserEmail = "someone@example.com"
            });

            GivenAllFilesCompleted();

            _coldRestoreRepository
                .Setup(r => r.TryCompleteRequestAsync("req-1", It.IsAny<RestoreRequestStatus>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            await Service().UpdateFileRequestStatus("req-1");

            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SendMail>>()), Times.Never);
        }

        /// <summary>
        /// The cold window can overlap blobs the lifecycle policy has already moved to Archive.
        /// Reading one fails with HTTP 409, so planning has to reject it up front with a message
        /// that tells the user to use archive restore instead of surfacing a raw Azure error.
        /// </summary>
        [Fact]
        public async Task ProcessRestoreAsync_FailsArchiveTierFilesWithAnActionableMessage()
        {
            var day = new DateTime(2026, 3, 17, 0, 0, 0, DateTimeKind.Utc);

            _coldRestoreRepository
                .Setup(r => r.TryBeginProcessingAsync("req-1", It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            _coldRestoreRepository
                .Setup(r => r.FileProgressExistsAsync("req-1", It.IsAny<RestoreDataType>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            _configRepository
                .Setup(r => r.GetLmtArchiveRestoreConfigurationsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LmtArchiveRestoreConfigurations { RetentionDay = 7 });

            _blobStorage
                .Setup(b => b.GetTierStateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new BlobTierState(Exists: true, IsArchived: true));

            var created = new List<LogTraceRestoreFileProgressRecord>();
            _coldRestoreRepository
                .Setup(r => r.CreateFileProgressAsync(It.IsAny<LogTraceRestoreFileProgressRecord>(), It.IsAny<CancellationToken>()))
                .Callback<LogTraceRestoreFileProgressRecord, CancellationToken>((record, _) => created.Add(record))
                .Returns(Task.CompletedTask);

            _coldRestoreRepository
                .Setup(r => r.GetFileProgressByRequestIdAsync("req-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => created);

            _coldRestoreRepository
                .Setup(r => r.GetPendingFileProgressByRequestIdAsync("req-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);

            GivenRequest(new RestoreRequestRecord
            {
                RequestId = "req-1",
                TenantId = "tenant-a",
                Status = RestoreRequestStatus.InProgress
            });

            await Service().ProcessRestoreAsync(new ColdRestoreMessage
            {
                RequestId = "req-1",
                TenantId = "tenant-a",
                StartDate = day,
                EndDate = day
            });

            created.Should().HaveCount(2);
            created.Should().OnlyContain(record => record.Status == RestoreFileProgressStatus.Failed);
            created.Should().OnlyContain(record => record.ErrorMessage!.Contains("Archive tier", StringComparison.OrdinalIgnoreCase));

            // Nothing may be queued for reading: the read would come back 409, not data.
            _blobStorage.Verify(b => b.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ProcessRestoreAsync_PlansReadableFilesAsPending()
        {
            var day = new DateTime(2026, 3, 17, 0, 0, 0, DateTimeKind.Utc);

            _coldRestoreRepository
                .Setup(r => r.TryBeginProcessingAsync("req-1", It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            _coldRestoreRepository
                .Setup(r => r.FileProgressExistsAsync("req-1", It.IsAny<RestoreDataType>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            _configRepository
                .Setup(r => r.GetLmtArchiveRestoreConfigurationsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LmtArchiveRestoreConfigurations { RetentionDay = 7 });

            _blobStorage
                .Setup(b => b.GetTierStateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new BlobTierState(Exists: true, IsArchived: false));

            var created = new List<LogTraceRestoreFileProgressRecord>();
            _coldRestoreRepository
                .Setup(r => r.CreateFileProgressAsync(It.IsAny<LogTraceRestoreFileProgressRecord>(), It.IsAny<CancellationToken>()))
                .Callback<LogTraceRestoreFileProgressRecord, CancellationToken>((record, _) => created.Add(record))
                .Returns(Task.CompletedTask);

            _coldRestoreRepository
                .Setup(r => r.GetFileProgressByRequestIdAsync("req-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => created);

            _coldRestoreRepository
                .Setup(r => r.GetPendingFileProgressByRequestIdAsync("req-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);

            GivenRequest(new RestoreRequestRecord
            {
                RequestId = "req-1",
                TenantId = "tenant-a",
                Status = RestoreRequestStatus.InProgress
            });

            await Service().ProcessRestoreAsync(new ColdRestoreMessage
            {
                RequestId = "req-1",
                TenantId = "tenant-a",
                StartDate = day,
                EndDate = day
            });

            created.Should().HaveCount(2);
            created.Should().OnlyContain(record => record.Status == RestoreFileProgressStatus.Pending);
        }

        private void GivenCompletedRequestWithEmail(string? templateName = "restore-done")
        {
            TestBlocksContext.Set("tenant-a");
            GivenRequest(new RestoreRequestRecord
            {
                RequestId = "req-1",
                TenantId = "tenant-a",
                Status = RestoreRequestStatus.InProgress,
                UserEmail = "someone@example.com"
            });
            GivenAllFilesCompleted();
            GivenCompletionTransitionWon();
            _configRepository
                .Setup(r => r.GetLmtArchiveRestoreConfigurationsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LmtArchiveRestoreConfigurations
                {
                    RetentionDay = 7,
                    EmailTemplateConfig = new LogTraceRestoreEmailTConfig { TemplateName = templateName! }
                });
        }

        private void AssertNoMailQueued() =>
            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SendMail>>()), Times.Never);

        [Fact]
        public async Task RestoreMail_IsQueuedToTheMailListenerWithSendPhoneNumberAsEmail()
        {
            GivenCompletedRequestWithEmail();
            _mailDb.UserExists = false; // restore mail is not limited to registered users

            await Service().UpdateFileRequestStatus("req-1");

            _messageClient.Verify(m => m.SendToConsumerAsync(It.Is<ConsumerMessage<SendMail>>(msg =>
                msg.ConsumerName == "blocks_email_listener"
                && msg.Payload.Purpose == "restore-done"
                && msg.Payload.Language == "en-US"
                && msg.Payload.To.Single() == "someone@example.com"
                && msg.Payload.SendPhoneNumberAsEmail
                && msg.Payload.BodyDataContext.ContainsKey("tier")
                && msg.Payload.BodyDataContext.ContainsKey("status"))), Times.Once);
        }

        [Theory]
        [InlineData("restore-done")]
        [InlineData("")]
        public async Task RestoreMail_LogsTheRequestIdAndNeverTheAddress(string templateName)
        {
            GivenCompletedRequestWithEmail(templateName);

            await Service().UpdateFileRequestStatus("req-1");

            var lines = _logger.Invocations.Select(i => i.Arguments[2].ToString()!).ToList();
            lines.Should().Contain(line => line.Contains("email notification", StringComparison.OrdinalIgnoreCase) && line.Contains("req-1"));
            lines.Should().NotContain(line => line.Contains("example.com"));
        }

        [Fact]
        public void RestoreMail_PayloadTypeIsNamedSendMail()
        {
            // Genesis routes by payload type name; the logic listener consumes "SendMail".
            typeof(SendMail).Name.Should().Be("SendMail");
            Blocks.Lmt.Utilities.Constants.MailQueue.Should().Be("blocks_email_listener");
        }

        [Fact]
        public async Task RestoreMail_EnqueueThrows_DoesNotFailTheRequest()
        {
            GivenCompletedRequestWithEmail();
            _messageClient.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SendMail>>()))
                .ThrowsAsync(new InvalidOperationException("queue down"));

            var act = async () => await Service().UpdateFileRequestStatus("req-1");

            await act.Should().NotThrowAsync();
            _coldRestoreRepository.Verify(
                r => r.TryCompleteRequestAsync("req-1", It.IsAny<RestoreRequestStatus>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task RestoreMail_TemplateMissing_QueuesNothing()
        {
            GivenCompletedRequestWithEmail();
            _mailDb.TemplateExists = false;

            await Service().UpdateFileRequestStatus("req-1");

            AssertNoMailQueued();
        }

        [Fact]
        public async Task RestoreMail_MailServerConfigMissing_QueuesNothing()
        {
            GivenCompletedRequestWithEmail();
            _mailDb.ConfigExists = false;

            await Service().UpdateFileRequestStatus("req-1");

            AssertNoMailQueued();
        }

        [Fact]
        public async Task RestoreMail_NoTenantContext_QueuesNothing()
        {
            GivenCompletedRequestWithEmail();
            BlocksContext.ClearContext();

            await Service().UpdateFileRequestStatus("req-1");

            AssertNoMailQueued();
        }

        private void GivenRequest(RestoreRequestRecord record) =>
            _coldRestoreRepository
                .Setup(r => r.GetRequestByIdAsync(record.RequestId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(record);

        private void GivenAllFilesCompleted() =>
            _coldRestoreRepository
                .Setup(r => r.GetFileProgressByRequestIdAsync("req-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new LogTraceRestoreFileProgressRecord
                    {
                        RequestId = "req-1",
                        DataType = RestoreDataType.Log,
                        Status = RestoreFileProgressStatus.Completed,
                        RowsRestored = 10
                    }
                ]);

        private void GivenCompletionTransitionWon() =>
            _coldRestoreRepository
                .Setup(r => r.TryCompleteRequestAsync("req-1", It.IsAny<RestoreRequestStatus>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

        /// <summary>
        /// A tenant that has never asked for a restore is the normal first-visit state, not a
        /// failure. Throwing here made the overview page's first load raise an exception on every
        /// fresh project, which the client could only absorb with a catch-all that hid real errors
        /// too.
        /// </summary>
        [Fact]
        public async Task GetLatestRequestIdAsync_ReturnsNoRequestId_WhenTheTenantHasNeverRequestedOne()
        {
            _coldRestoreRepository
                .Setup(r => r.GetLatestRequestIdByProjectKeyAsync(It.IsAny<string>(), "Cold", It.IsAny<CancellationToken>()))
                .ReturnsAsync((string?)null);

            var response = await Service().GetLatestRequestIdAsync(
                new GetLatestColdRestoreRequestIdRequest { SourceType = "Cold" });

            response.RequestId.Should().BeEmpty();
        }

        [Fact]
        public async Task GetLatestRequestIdAsync_ReturnsTheRequestId_WhenOneExists()
        {
            _coldRestoreRepository
                .Setup(r => r.GetLatestRequestIdByProjectKeyAsync(It.IsAny<string>(), "Cold", It.IsAny<CancellationToken>()))
                .ReturnsAsync("req-7");

            var response = await Service().GetLatestRequestIdAsync(
                new GetLatestColdRestoreRequestIdRequest { SourceType = "Cold" });

            response.RequestId.Should().Be("req-7");
        }

        [Fact]
        public async Task GetHotDataRetentionPeriodInDays_ComputesColdAndArchiveWindows()
        {
            _configRepository
                .Setup(r => r.GetLmtArchiveRestoreConfigurationsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LmtArchiveRestoreConfigurations
                {
                    HotDataRetentionPeriodInDays = 30,
                    ColdToArchiveLifeCycleInDays = 90,
                    RetentionDay = 7
                });

            var result = await Service().GetHotDataRetentionPeriodInDays();

            result.ColdDataSelectionDays.Should().Be(31);
            result.ArchiveDataSelectionDays.Should().Be(121);
        }

        /// <summary>
        /// The client used to derive the picker bounds itself from the day counts, computing
        /// "today" in the browser's local zone while the API computed it in UTC. The two disagree
        /// for part of every day, so the API now states the selectable dates outright.
        /// </summary>
        [Fact]
        public async Task GetHotDataRetentionPeriodInDays_StatesTheSelectableDates()
        {
            GivenConfig(hotRetentionDays: 1, coldToArchiveDays: 3, maxRestoreRangeDays: 7);

            var result = await Service().GetHotDataRetentionPeriodInDays();
            var today = DateTime.UtcNow.Date;

            result.ColdEarliestDate.Should().Be(today.AddDays(-5).ToString("yyyy-MM-dd"));
            result.ColdLatestDate.Should().Be(today.AddDays(-2).ToString("yyyy-MM-dd"));
            result.ArchiveLatestDate.Should().Be(today.AddDays(-6).ToString("yyyy-MM-dd"));
        }

        /// <summary>
        /// The dialog advertised a flat "Max 7 Days". With ColdToArchiveLifeCycleInDays = 3 the
        /// cold window is only four days wide, so seven was unreachable; the limit has to come
        /// from the same config the bounds come from.
        /// </summary>
        [Fact]
        public async Task GetHotDataRetentionPeriodInDays_NarrowsTheColdSpanToTheWindowWidth()
        {
            GivenConfig(hotRetentionDays: 1, coldToArchiveDays: 3, maxRestoreRangeDays: 7);

            var result = await Service().GetHotDataRetentionPeriodInDays();

            result.ColdMaxRangeDays.Should().Be(4);
            result.ArchiveMaxRangeDays.Should().Be(7);
        }

        /// <summary>
        /// Deployed configuration documents predate MaxRestoreRangeInDays, and Mongo deserializes
        /// a missing int to 0. Taken literally that would reject every request as too wide, so an
        /// absent value has to fall back to the previous hard-coded seven days.
        /// </summary>
        [Fact]
        public async Task GetHotDataRetentionPeriodInDays_FallsBackToSevenDaysWhenTheMaxRangeIsUnset()
        {
            _configRepository
                .Setup(r => r.GetLmtArchiveRestoreConfigurationsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LmtArchiveRestoreConfigurations
                {
                    HotDataRetentionPeriodInDays = 30,
                    ColdToArchiveLifeCycleInDays = 90,
                    RetentionDay = 1
                });

            var result = await Service().GetHotDataRetentionPeriodInDays();

            result.ColdMaxRangeDays.Should().Be(7);
            result.ArchiveMaxRangeDays.Should().Be(7);
        }

        [Fact]
        public async Task StartRestoreAsync_RejectsARangeWiderThanTheConfiguredMaximum()
        {
            // Window is 91 days wide here, so the range below sits comfortably inside the tier
            // bounds; only the configured span limit can reject it. The limit is deliberately not
            // 7 — the replaced code hard-coded 7, and a 7 here would pass either way.
            GivenConfig(hotRetentionDays: 30, coldToArchiveDays: 90, maxRestoreRangeDays: 3);
            var today = DateTime.UtcNow.Date;

            var act = () => Service().StartRestoreAsync(new StartColdRestoreRequest
            {
                ServiceName = "svc",
                StartDate = today.AddDays(-50),
                EndDate = today.AddDays(-46)
            });

            (await act.Should().ThrowAsync<ArgumentException>())
                .WithMessage("*3 days*");
        }

        [Fact]
        public async Task StartRestoreAsync_AcceptsARangeExactlyAtTheConfiguredMaximum()
        {
            // Guards the boundary: an off-by-one in the span check would reject this.
            GivenConfig(hotRetentionDays: 30, coldToArchiveDays: 90, maxRestoreRangeDays: 3);
            var today = DateTime.UtcNow.Date;

            var response = await Service().StartRestoreAsync(new StartColdRestoreRequest
            {
                ServiceName = "svc",
                StartDate = today.AddDays(-50),
                EndDate = today.AddDays(-48)
            });

            response.RequestId.Should().NotBeNullOrWhiteSpace();
        }

        private void GivenConfig(int hotRetentionDays, int coldToArchiveDays, int maxRestoreRangeDays) =>
            _configRepository
                .Setup(r => r.GetLmtArchiveRestoreConfigurationsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LmtArchiveRestoreConfigurations
                {
                    HotDataRetentionPeriodInDays = hotRetentionDays,
                    ColdToArchiveLifeCycleInDays = coldToArchiveDays,
                    MaxRestoreRangeInDays = maxRestoreRangeDays,
                    RetentionDay = 1
                });

        /// <summary>
        /// A run that dies part way through a file leaves some rows behind. The retry must clear
        /// those and read the blob again to restore the whole day; an earlier version reused the
        /// partial rows and reported a truncated day as a complete one, which is silent data loss.
        /// </summary>
        [Fact]
        public async Task RestoreLogFileAsync_ClearsStaleRowsThenRestoresEveryRowFromTheBlob()
        {
            var file = LogFileProgress();

            _configRepository
                .Setup(r => r.GetLmtArchiveRestoreConfigurationsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LmtArchiveRestoreConfigurations { RetentionDay = 7 });

            _blobStorage
                .Setup(b => b.OpenReadAsync(file.BlobPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MemoryStream([1, 2, 3]));

            _coldRestoreParquetReader
                .Setup(r => r.ReadLogsAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .Returns(AsyncRows(LogRows(5)));

            var inserted = new List<RestoreLogResultRecord>();
            _coldRestoreResultRepository
                .Setup(r => r.InsertLogResultsAsync(It.IsAny<List<RestoreLogResultRecord>>(), It.IsAny<CancellationToken>()))
                .Callback<List<RestoreLogResultRecord>, CancellationToken>((rows, _) => inserted.AddRange(rows))
                .Returns(Task.CompletedTask);

            var restored = await Service().RestoreLogFileAsync(file);

            restored.Should().Be(5);
            inserted.Should().HaveCount(5);
            inserted.Select(r => r.Message).Should().BeEquivalentTo(["row-0", "row-1", "row-2", "row-3", "row-4"]);
            _coldRestoreResultRepository.Verify(
                r => r.DeleteLogResultsByRequestAndDateAsync(file.RequestId, file.FileDate, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task RestoreTraceFileAsync_ClearsStaleRowsThenRestoresEveryRowFromTheBlob()
        {
            var file = TraceFileProgress();

            _configRepository
                .Setup(r => r.GetLmtArchiveRestoreConfigurationsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LmtArchiveRestoreConfigurations { RetentionDay = 7 });

            _blobStorage
                .Setup(b => b.OpenReadAsync(file.BlobPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MemoryStream([1, 2, 3]));

            _coldRestoreParquetReader
                .Setup(r => r.ReadTracesAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .Returns(AsyncRows(TraceRows(4)));

            var inserted = new List<RestoreTraceResultRecord>();
            _coldRestoreResultRepository
                .Setup(r => r.InsertTraceResultsAsync(It.IsAny<List<RestoreTraceResultRecord>>(), It.IsAny<CancellationToken>()))
                .Callback<List<RestoreTraceResultRecord>, CancellationToken>((rows, _) => inserted.AddRange(rows))
                .Returns(Task.CompletedTask);

            var restored = await Service().RestoreTraceFileAsync(file);

            restored.Should().Be(4);
            inserted.Should().HaveCount(4);
            inserted.Select(r => r.TraceId).Should().BeEquivalentTo(["trace-0", "trace-1", "trace-2", "trace-3"]);
            _coldRestoreResultRepository.Verify(
                r => r.DeleteTraceResultsByRequestAndDateAsync(file.RequestId, file.FileDate, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        private static LogTraceRestoreFileProgressRecord LogFileProgress() => new()
        {
            RequestId = "req-1",
            TenantId = "tenant-a",
            DataType = RestoreDataType.Log,
            FileDate = new DateTime(2026, 3, 17, 0, 0, 0, DateTimeKind.Utc),
            BlobPath = "Tenants/tenant-a/logs/logs_tenant-a_20260317_20260318.parquet"
        };

        private static LogTraceRestoreFileProgressRecord TraceFileProgress() => new()
        {
            RequestId = "req-1",
            TenantId = "tenant-a",
            DataType = RestoreDataType.Trace,
            FileDate = new DateTime(2026, 3, 17, 0, 0, 0, DateTimeKind.Utc),
            BlobPath = "Tenants/tenant-a/traces/traces_tenant-a_20260317_20260318.parquet"
        };

        private static List<RestoreLogRow> LogRows(int count) =>
            [.. Enumerable.Range(0, count).Select(i => new RestoreLogRow { Message = $"row-{i}", Timestamp = DateTime.UtcNow })];

        private static List<RestoreTraceRow> TraceRows(int count) =>
            [.. Enumerable.Range(0, count).Select(i => new RestoreTraceRow { TraceId = $"trace-{i}", Timestamp = DateTime.UtcNow })];

        private static async IAsyncEnumerable<T> AsyncRows<T>(IEnumerable<T> rows)
        {
            foreach (var row in rows)
            {
                yield return row;
            }

            await Task.CompletedTask;
        }

        // ---- read-time masking of restored data --------------------------------------------------------------
        // A restore returns what the archive holds, so it must mask what the live Log and Trace pages mask; otherwise
        // restoring a day is a way to read session ids and tokens. Test values are made up.

        private const string Masked = "***REDACTED***";
        private const string Sid = "0a1b2c3d4e5f60718293a4b5c6d7e8f9";
        private const string Password = "pw-for-tests-only";

        private static SingleTraceProjection SpanWithSecrets() => new()
        {
            TraceId = "trace-1",
            Attributes = new Dictionary<string, object?>
            {
                ["Key"] = "revoked_session:" + Sid,
                ["SecurityContext"] = "{\"SessionId\":\"" + Sid + "\"}",
                ["http.route"] = "/api/users"
            },
            Baggage = new Dictionary<string, string> { ["Authorization"] = "Bearer abc" }
        };

        private static LogProjection LogWithSecrets() => new()
        {
            Message = "login failed password=" + Password,
            Exception = "System.Exception: password=" + Password
        };

        private static void ShouldBeMasked(SingleTraceProjection span)
        {
            span.Attributes["Key"].Should().Be("revoked_session:" + Masked);
            span.Attributes["SecurityContext"].Should().Be(Masked);
            span.Attributes["http.route"].Should().Be("/api/users");
            span.Baggage["Authorization"].Should().Be(Masked);
        }

        private static void ShouldBeMasked(LogProjection log)
        {
            log.Message.Should().NotContain(Password).And.Contain(Masked);
            log.Exception.Should().NotContain(Password).And.Contain(Masked);
        }

        [Fact]
        public async Task GetRestoredTracesAsync_MasksSessionIdsAndCredentials()
        {
            _coldRestoreResultRepository
                .Setup(r => r.GetRestoredTracesAsync(It.IsAny<GetRestoredTracesRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((new List<SingleTraceProjection> { SpanWithSecrets() }.AsQueryable(), 1L));

            var response = await Service().GetRestoredTracesAsync(new GetRestoredTracesRequest { RequestId = "req-1" });

            ShouldBeMasked(response.Data.Single());
            response.TotalCount.Should().Be(1);
        }

        [Fact]
        public async Task GetRestoredTraceAsync_MasksSessionIdsAndCredentials()
        {
            _coldRestoreResultRepository
                .Setup(r => r.GetRestoredTraceAsync(It.IsAny<GetRestoredTraceRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<SingleTraceProjection> { SpanWithSecrets() }.AsQueryable());

            var response = await Service().GetRestoredTraceAsync(new GetRestoredTraceRequest { RequestId = "req-1", TraceId = "trace-1" });

            ShouldBeMasked(response.Data.Single());
            response.TotalCount.Should().Be(1);
        }

        [Fact]
        public async Task GetRestoredLogsAsync_MasksCredentials()
        {
            _coldRestoreResultRepository
                .Setup(r => r.GetRestoredLogsAsync(It.IsAny<GetRestoredLogsRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((new List<LogProjection> { LogWithSecrets() }.AsQueryable(), 1L));

            var response = await Service().GetRestoredLogsAsync(new GetRestoredLogsRequest { RequestId = "req-1" });

            ShouldBeMasked(response.Data.Cast<LogProjection>().Single());
        }

        [Fact]
        public async Task GetRestoredLogsByTraceAsync_MasksCredentials()
        {
            _coldRestoreResultRepository
                .Setup(r => r.GetRestoredLogsByTraceAsync(It.IsAny<GetRestoredLogsByTraceRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((new List<LogProjection> { LogWithSecrets() }.AsQueryable(), 1L));

            var response = await Service().GetRestoredLogsByTraceAsync(new GetRestoredLogsByTraceRequest { RequestId = "req-1", TraceId = "trace-1" });

            ShouldBeMasked(response.Data.Cast<LogProjection>().Single());
        }

        [Theory]
        [InlineData("Trace")]
        [InlineData("Log")]
        [InlineData("Both")]
        public async Task BuildJsonDownloadAsync_MasksSessionIdsAndCredentials(string dataType)
        {
            TestBlocksContext.Set("tenant-a");
            _coldRestoreRepository
                .Setup(r => r.GetRequestByIdAsync("req-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new RestoreRequestRecord { RequestId = "req-1", TenantId = "tenant-a" });
            _coldRestoreResultRepository
                .Setup(r => r.GetTraceResultsForDownloadAsync("req-1", "tenant-a", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<RestoreTraceResultRecord> { new RestoreTraceResultRecord
                {
                    RequestId = "req-1",
                    TenantId = "tenant-a",
                    AttributesJson = "{\"Key\":\"revoked_session:" + Sid + "\",\"SecurityContext\":\"{\\\"SessionId\\\":\\\"" + Sid + "\\\"}\"}",
                    Baggage = "{\"Authorization\":\"Bearer abc\"}"
                } });
            _coldRestoreResultRepository
                .Setup(r => r.GetLogResultsForDownloadAsync("req-1", "tenant-a", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<RestoreLogResultRecord> { new RestoreLogResultRecord { RequestId = "req-1", TenantId = "tenant-a", Message = "login failed password=" + Password } });

            var result = await Service().BuildJsonDownloadAsync(new DownloadColdRestoreJsonRequest { RequestId = "req-1", DataType = dataType });

            var text = await ReadAllText(result);
            text.Should().NotContain(Sid).And.NotContain(Password).And.NotContain("Bearer abc");
            if (dataType != "Log") text.Should().Contain("revoked_session:" + Masked);
            if (dataType != "Trace") text.Should().Contain("password=" + Masked);
        }

        // The JSON download is one file per data type, or a zip holding traces.json and logs.json for "Both".
        private static async Task<string> ReadAllText(ColdRestoreDownloadResult result)
        {
            if (result.ContentType != "application/zip")
            {
                using var reader = new StreamReader(result.Content);
                return await reader.ReadToEndAsync();
            }

            using var archive = new System.IO.Compression.ZipArchive(result.Content, System.IO.Compression.ZipArchiveMode.Read);
            var parts = new List<string>();
            foreach (var entry in archive.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                parts.Add(await reader.ReadToEndAsync());
            }

            return string.Join("\n", parts);
        }
    }
}
