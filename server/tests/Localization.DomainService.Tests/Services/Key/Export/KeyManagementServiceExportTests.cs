using Blocks.Genesis;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Shared.Utilities;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StorageDriver;
using System.IO.Compression;
using System.Net;
using System.Text;
using Xunit;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests.Services.Key.Export
{
    /// <summary>SPEC23 §6.1 and §6.5: request checks, the export record's lifecycle and the job's failure codes.</summary>
    [Collection(ExportRetryDelayCollection.Name)]
    public sealed class KeyManagementServiceExportTests : IDisposable
    {
        private const string SecretValue = "Streng geheimer Wert";

        private readonly Mock<IKeyRepository> _repo = new();
        private readonly Mock<IMessageClient> _messages = new();
        private readonly Mock<IStorageDriverService> _storage = new();
        private readonly Mock<IServiceProvider> _services = new();
        private readonly Mock<INotificationService> _notifications = new();
        private readonly ListLogger _logger = new();
        private readonly StubHandler _http = new();
        private readonly KeyManagementService _service;
        private readonly IReadOnlyList<TimeSpan> _savedDelays;

        private readonly List<UilmExportedFile> _inserted = [];
        private readonly List<UilmExportedFile> _finished = [];
        private readonly List<GetPreSignedUrlForUploadRequest> _presigns = [];

        public KeyManagementServiceExportTests()
        {
            TestBlocksContext.Set("proj");
            _savedDelays = KeyManagementService.ExportRecordRetryDelays;
            KeyManagementService.ExportRecordRetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];

            _services.Setup(s => s.GetService(typeof(JsonOutputGeneratorService))).Returns(new JsonOutputGeneratorService(NullLogger<XlsxOutputGeneratorService>.Instance));
            _services.Setup(s => s.GetService(typeof(CsvOutputGeneratorService))).Returns(new CsvOutputGeneratorService(NullLogger<CsvOutputGeneratorService>.Instance));
            _services.Setup(s => s.GetService(typeof(XlsxOutputGeneratorService))).Returns(new XlsxOutputGeneratorService(NullLogger<XlsxOutputGeneratorService>.Instance));
            _services.Setup(s => s.GetService(typeof(XlfOutputGeneratorService))).Returns(new XlfOutputGeneratorService(NullLogger<XlfOutputGeneratorService>.Instance));
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_http, disposeHandler: false));
            _services.Setup(s => s.GetService(typeof(IHttpClientFactory))).Returns(factory.Object);

            _repo.Setup(r => r.GetLanguageSettingAsync(It.IsAny<string>())).ReturnsAsync(new BlocksLanguage { LanguageCode = "en-US", IsDefault = true });
            _repo.Setup(r => r.GetAllLanguagesAsync(It.IsAny<string>())).ReturnsAsync(() =>
            [
                new() { LanguageCode = "en-US", IsDefault = true },
                new() { LanguageCode = "de-DE" },
                new() { LanguageCode = "fr-FR" },
            ]);
            _repo.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(() => [new() { ItemId = "m1", ModuleName = "common" }]);
            _repo.Setup(r => r.GetUilmResourceKeysForExportAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>()))
                .ReturnsAsync(() =>
                [
                    new() { ItemId = "k2", ModuleId = "m1", KeyName = "SAVE", Resources = [new Resource { Culture = "en-US", Value = "Save" }, new Resource { Culture = "de-DE", Value = SecretValue }] },
                    new() { ItemId = "k1", ModuleId = "m1", KeyName = "EMPTY", Resources = null },
                ]);
            _repo.Setup(r => r.SaveUilmExportedFileAsync(It.IsAny<UilmExportedFile>()))
                .Callback<UilmExportedFile>(_inserted.Add).Returns(Task.CompletedTask);
            _repo.Setup(r => r.FinishUilmExportedFileAsync(It.IsAny<UilmExportedFile>()))
                .Callback<UilmExportedFile>(_finished.Add).ReturnsAsync(true);

            _storage.Setup(s => s.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
                .Callback<GetPreSignedUrlForUploadRequest>(_presigns.Add)
                .ReturnsAsync(new GetPreSignedUrlForUploadResponse { UploadUrl = "https://storage.test/upload?sig=secret", UploadCompletionRequired = false });

            var storageHelper = new StorageHelper(NullLogger<StorageHelper>.Instance, _storage.Object, factory.Object);
            _service = new KeyManagementService(
                _repo.Object,
                new Mock<IKeyTimelineRepository>().Object,
                new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object,
                _logger,
                new Mock<ILanguageManagementService>().Object,
                new Mock<IModuleManagementService>().Object,
                _messages.Object,
                new Mock<IAssistantService>().Object,
                _storage.Object,
                storageHelper,
                _services.Object,
                _notifications.Object,
                new Mock<IGlossaryRepository>().Object);
        }

        public void Dispose()
        {
            KeyManagementService.ExportRecordRetryDelays = _savedDelays;
            _http.Dispose();
        }

        private void ArrangeRecord(string status, DateTime? createDate = null, string fileId = "file-1") =>
            _repo.Setup(r => r.GetUilmExportedFileAsync(fileId)).ReturnsAsync(new UilmExportedFile
            {
                FileId = fileId,
                FileName = "uilm_csv_20261202093015.csv",
                CreateDate = createDate ?? DateTime.UtcNow,
                CreatedBy = "user-7",
                Status = status,
                OutputType = "Csv",
                MessageCoRelationId = "corr-1",
            });

        private static UilmExportEvent Event(OutputType outputType = OutputType.Csv, List<string>? languages = null, string? referenceFileId = null) => new()
        {
            FileId = "file-1",
            FileName = "uilm_csv_20261202093015.csv",
            ProjectKey = "proj",
            OutputType = outputType,
            MessageCoRelationId = "corr-1",
            Languages = languages ?? [],
            ReferenceFileId = referenceFileId!,
        };

        // ---- §6.1 request checks ----

        [Theory]
        [InlineData(OutputType.Xml)]
        [InlineData(OutputType.Text)]
        [InlineData((OutputType)9)]
        public async Task C1_unsupported_output_types_are_refused_without_a_record_or_event(OutputType outputType)
        {
            var response = await _service.QueueUilmExportAsync(new UilmExportRequest { OutputType = outputType });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().Contain("OutputType", "UNSUPPORTED_OUTPUT_TYPE");
            VerifyNothingQueued();
        }

        [Fact]
        public async Task C2_a_start_after_the_end_is_refused()
        {
            var response = await _service.QueueUilmExportAsync(new UilmExportRequest
            {
                OutputType = OutputType.Xlsx,
                StartDate = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
                EndDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            });

            response.Errors.Should().Contain("EndDate", "INVALID_DATE_RANGE");
            VerifyNothingQueued();
        }

        [Fact]
        public async Task C3_languages_the_project_does_not_have_are_refused_when_none_match()
        {
            var response = await _service.QueueUilmExportAsync(new UilmExportRequest { OutputType = OutputType.Json, Languages = ["xx-XX"] });

            response.Errors.Should().Contain("Languages", "NO_KNOWN_LANGUAGES");
            VerifyNothingQueued();
        }

        [Fact]
        public async Task C4_a_project_without_a_default_language_is_refused_at_request_time()
        {
            _repo.Setup(r => r.GetLanguageSettingAsync(It.IsAny<string>())).ReturnsAsync((BlocksLanguage)null!);

            var response = await _service.QueueUilmExportAsync(new UilmExportRequest { OutputType = OutputType.Json });

            response.Errors.Should().Contain("Languages", "NO_DEFAULT_LANGUAGE");
            VerifyNothingQueued();
        }

        [Fact]
        public async Task A_correlation_id_over_128_characters_is_refused()
        {
            var response = await _service.QueueUilmExportAsync(new UilmExportRequest { OutputType = OutputType.Json, MessageCoRelationId = new string('c', 129) });

            response.Errors.Should().Contain("MessageCoRelationId", "TOO_LONG");
            VerifyNothingQueued();
        }

        private void VerifyNothingQueued()
        {
            _inserted.Should().BeEmpty();
            _messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<UilmExportEvent>>()), Times.Never);
        }

        [Fact]
        public async Task H1_H4_a_valid_request_records_in_progress_normalised_and_queues_the_event()
        {
            ConsumerMessage<UilmExportEvent>? sent = null;
            _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<UilmExportEvent>>()))
                .Callback<ConsumerMessage<UilmExportEvent>>(m => sent = m).Returns(Task.CompletedTask);
            var start = new DateTime(2026, 11, 30, 18, 0, 0, DateTimeKind.Utc);
            var end = new DateTime(2026, 12, 3, 17, 59, 59, 999, DateTimeKind.Utc);

            var response = await _service.QueueUilmExportAsync(new UilmExportRequest
            {
                OutputType = OutputType.Csv,
                Languages = ["DE-de", "it-IT", "de-DE", " "],
                AppIds = ["m1", "m1"],
                StartDate = start,
                EndDate = end,
                MessageCoRelationId = "corr-1",
                ReferenceFileId = Guid.NewGuid().ToString(),
                CallerTenantId = "ignored",
            });

            response.IsSuccess.Should().BeTrue();
            response.FileId.Should().NotBeNullOrEmpty();
            response.FileName.Should().MatchRegex(@"^uilm_csv_\d{14}\.csv$");
            var record = _inserted.Should().ContainSingle().Subject;
            record.FileId.Should().Be(response.FileId);
            record.FileName.Should().Be(response.FileName);
            record.Status.Should().Be("InProgress");
            record.OutputType.Should().Be("Csv");
            record.Languages.Should().Equal("de-DE");
            record.IgnoredLanguages.Should().Equal("it-IT");
            record.ModuleIds.Should().Equal("m1");
            record.StartDate.Should().Be(start);
            record.EndDate.Should().Be(end);
            record.CreatedBy.Should().Be("test-user");
            record.MessageCoRelationId.Should().Be("corr-1");
            record.CreateDate.Kind.Should().Be(DateTimeKind.Utc);
            sent!.Payload.FileId.Should().Be(response.FileId);
            sent.Payload.FileName.Should().Be(response.FileName);
            sent.Payload.RequestedAt.Should().Be(record.CreateDate);
            sent.Payload.Languages.Should().Equal("de-DE");
            sent.Payload.ProjectKey.Should().Be("proj");
        }

        [Fact]
        public async Task The_file_name_carries_the_utc_queue_time()
        {
            var before = DateTime.UtcNow.AddSeconds(-1);
            var response = await _service.QueueUilmExportAsync(new UilmExportRequest { OutputType = OutputType.Xlf });
            var after = DateTime.UtcNow.AddSeconds(1);

            response.FileName.Should().MatchRegex(@"^uilm_xlf_\d{14}\.zip$");
            var stamp = DateTime.ParseExact(response.FileName!.Substring(9, 14), "yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
            stamp.Should().BeOnOrAfter(before.AddTicks(-(before.Ticks % TimeSpan.TicksPerSecond))).And.BeOnOrBefore(after);
        }

        [Fact]
        public async Task C12_when_the_event_cannot_be_sent_the_record_fails_with_queue_failed_and_the_error_propagates()
        {
            _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<UilmExportEvent>>())).ThrowsAsync(new InvalidOperationException("bus down"));

            var act = () => _service.QueueUilmExportAsync(new UilmExportRequest { OutputType = OutputType.Json });

            await act.Should().ThrowAsync<InvalidOperationException>();
            var finished = _finished.Should().ContainSingle().Subject;
            finished.FileId.Should().Be(_inserted.Single().FileId);
            finished.Status.Should().Be("Failed");
            finished.ErrorCode.Should().Be("QUEUE_FAILED");
        }

        [Fact]
        public void Language_normalisation_keeps_the_project_spelling_and_request_order()
        {
            var (languages, ignored) = KeyManagementService.NormalizeExportLanguages(
                ["fr-fr", "EN-us", "xx", "XX", "fr-FR", null!, ""],
                [new() { LanguageCode = "en-US" }, new() { LanguageCode = "fr-FR" }]);

            languages.Should().Equal("fr-FR", "en-US");
            ignored.Should().Equal("xx");
        }

        // ---- §6.5 the job ----

        [Fact]
        public async Task H2_H8_a_ready_export_is_uploaded_private_under_its_id_and_name_and_finished_with_counts()
        {
            ArrangeRecord("InProgress");

            var outcome = await _service.RunUilmExportAsync(Event());

            outcome.Status.Should().Be("Ready");
            outcome.ShouldNotify.Should().BeTrue();
            outcome.KeyCount.Should().Be(2);
            outcome.CreatedBy.Should().Be("user-7");
            outcome.MessageCoRelationId.Should().Be("corr-1");
            var presign = _presigns.Should().ContainSingle().Subject;
            presign.AccessModifier.Should().Be("Private");
            presign.ItemId.Should().Be("file-1");
            presign.Name.Should().Be("uilm_csv_20261202093015.csv");
            presign.MetaData.Should().Contain("UILM Export Data");
            _http.Bodies.Should().ContainSingle().Which.Take(3).Should().Equal(new byte[] { 0xEF, 0xBB, 0xBF });
            var finished = _finished.Should().ContainSingle().Subject;
            finished.Status.Should().Be("Ready");
            finished.KeyCount.Should().Be(2);
            finished.SizeBytes.Should().Be(_http.Bodies.Single().Length);
            finished.CompletedAt.Should().NotBeNull();
            finished.ErrorCode.Should().BeNull();
        }

        [Fact]
        public async Task H3_the_json_job_writes_only_the_requested_languages()
        {
            ArrangeRecord("InProgress");

            await _service.RunUilmExportAsync(Event(OutputType.Json, ["de-DE"]));

            var json = Encoding.UTF8.GetString(_http.Bodies.Single());
            json.Should().Contain("\"de-DE\"").And.NotContain("\"en-US\"");
        }

        [Fact]
        public async Task C4_no_default_language_at_run_time_fails_the_record()
        {
            ArrangeRecord("InProgress");
            _repo.Setup(r => r.GetLanguageSettingAsync(It.IsAny<string>())).ReturnsAsync((BlocksLanguage)null!);

            var outcome = await _service.RunUilmExportAsync(Event());

            outcome.Status.Should().Be("Failed");
            outcome.ErrorCode.Should().Be("NO_DEFAULT_LANGUAGE");
            outcome.ErrorMessage.Should().Be("The project has no default language. Set one in Configure and export again.");
            _finished.Single().ErrorCode.Should().Be("NO_DEFAULT_LANGUAGE");
            _presigns.Should().BeEmpty();
        }

        [Fact]
        public async Task C7_an_xlsx_cell_over_the_limit_fails_without_uploading()
        {
            ArrangeRecord("InProgress");
            _repo.Setup(r => r.GetUilmResourceKeysForExportAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>()))
                .ReturnsAsync([new() { ItemId = "k", ModuleId = "m1", KeyName = "LEGAL_TEXT", Resources = [new Resource { Culture = "de-DE", Value = new string('x', 32768) }] }]);

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlsx));

            outcome.ErrorCode.Should().Be("XLSX_CELL_TOO_LONG");
            outcome.ErrorMessage.Should().Contain("common/LEGAL_TEXT").And.Contain("de-DE");
            outcome.Unexpected.Should().BeNull();
            _presigns.Should().BeEmpty();
        }

        [Theory]
        [InlineData("presign")]
        [InlineData("put")]
        [InlineData("complete")]
        [InlineData("throws")]
        public async Task C8_an_upload_failure_fails_with_upload_failed(string step)
        {
            ArrangeRecord("InProgress");
            switch (step)
            {
                case "presign":
                    _storage.Setup(s => s.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>())).ReturnsAsync((GetPreSignedUrlForUploadResponse)null!);
                    break;
                case "put":
                    _http.Status = HttpStatusCode.Forbidden;
                    break;
                case "complete":
                    _storage.Setup(s => s.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
                        .ReturnsAsync(new GetPreSignedUrlForUploadResponse { UploadUrl = "https://storage.test/u", UploadCompletionRequired = true, FileVersionId = "v" });
                    _storage.Setup(s => s.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()))
                        .ReturnsAsync(new CompleteUploadResponse { VerificationStatus = Blocks.Genesis.Entities.Data.FileVerificationStatus.Rejected });
                    break;
                default:
                    _http.Throw = true;
                    break;
            }

            var outcome = await _service.RunUilmExportAsync(Event());

            outcome.Status.Should().Be("Failed");
            outcome.ErrorCode.Should().Be("UPLOAD_FAILED");
            outcome.ErrorMessage.Should().Be("The file could not be saved to storage. Try again.");
            outcome.ShouldNotify.Should().BeTrue();
            outcome.Unexpected.Should().BeNull();
            _finished.Single().Status.Should().Be("Failed");
        }

        [Fact]
        public async Task C9_an_unexpected_error_is_internal_error_with_a_clean_message_and_is_handed_back_to_rethrow()
        {
            ArrangeRecord("InProgress");
            var boom = new InvalidOperationException("Mongo at mongodb://secret-host:27017 exploded at frame X");
            _repo.Setup(r => r.GetUilmResourceKeysForExportAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>())).ThrowsAsync(boom);

            var outcome = await _service.RunUilmExportAsync(Event());

            outcome.ErrorCode.Should().Be("INTERNAL_ERROR");
            outcome.Unexpected.Should().BeSameAs(boom);
            outcome.ErrorMessage.Should().Be("The export failed unexpectedly. Try again; if it fails again, contact support with the file id.");
            _finished.Single().ErrorMessage.Should().NotContain("mongodb").And.NotContain("exploded");
        }

        [Theory]
        [InlineData("Ready")]
        [InlineData("Failed")]
        public async Task C10_a_redelivery_of_a_finished_export_does_nothing(string status)
        {
            ArrangeRecord(status);

            var outcome = await _service.RunUilmExportAsync(Event());

            outcome.ShouldNotify.Should().BeFalse();
            _presigns.Should().BeEmpty();
            _finished.Should().BeEmpty();
            _inserted.Should().BeEmpty();
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("already finished"));
        }

        [Fact]
        public async Task C10_a_concurrent_delivery_that_finished_first_wins_and_this_one_does_not_notify()
        {
            ArrangeRecord("InProgress");
            _repo.Setup(r => r.FinishUilmExportedFileAsync(It.IsAny<UilmExportedFile>())).ReturnsAsync(false);

            var outcome = await _service.RunUilmExportAsync(Event());

            outcome.ShouldNotify.Should().BeFalse();
        }

        [Fact]
        public async Task C11_an_export_in_progress_for_over_60_minutes_is_failed_as_timed_out_and_not_run()
        {
            ArrangeRecord("InProgress", DateTime.UtcNow.AddMinutes(-61));

            var outcome = await _service.RunUilmExportAsync(Event());

            outcome.Status.Should().Be("Failed");
            outcome.ErrorCode.Should().Be("EXPORT_TIMED_OUT");
            outcome.ShouldNotify.Should().BeTrue();
            _finished.Single().ErrorCode.Should().Be("EXPORT_TIMED_OUT");
            _presigns.Should().BeEmpty();
            _repo.Verify(r => r.GetUilmResourceKeysForExportAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>()), Times.Never);
        }

        [Fact]
        public async Task C13_a_ready_update_that_fails_after_three_retries_is_reported_as_record_failed()
        {
            ArrangeRecord("InProgress");
            var attempts = 0;
            _repo.Setup(r => r.FinishUilmExportedFileAsync(It.IsAny<UilmExportedFile>()))
                .Callback(() => attempts++).ThrowsAsync(new TimeoutException("db"));

            var outcome = await _service.RunUilmExportAsync(Event());

            attempts.Should().Be(4, "one attempt and three retries");
            outcome.Status.Should().Be("Failed");
            outcome.ErrorCode.Should().Be("RECORD_FAILED");
            outcome.ShouldNotify.Should().BeTrue();
            _presigns.Should().ContainSingle("the uploaded file is left in Storage");
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("file-1"));
        }

        [Fact]
        public async Task C13_a_ready_update_that_succeeds_on_a_retry_stays_ready()
        {
            ArrangeRecord("InProgress");
            var attempts = 0;
            _repo.Setup(r => r.FinishUilmExportedFileAsync(It.IsAny<UilmExportedFile>()))
                .ReturnsAsync(() => ++attempts < 3 ? throw new TimeoutException("db") : true);

            var outcome = await _service.RunUilmExportAsync(Event());

            outcome.Status.Should().Be("Ready");
        }

        [Fact]
        public async Task C19_an_event_without_a_record_or_file_name_exports_with_a_utc_name_and_inserts_the_record()
        {
            var evt = Event();
            evt.FileName = null;

            var outcome = await _service.RunUilmExportAsync(evt);

            outcome.Status.Should().Be("Ready");
            outcome.FileName.Should().MatchRegex(@"^uilm_csv_\d{14}\.csv$");
            _presigns.Single().Name.Should().Be(outcome.FileName);
            var record = _inserted.Should().ContainSingle().Subject;
            record.FileId.Should().Be("file-1");
            record.Status.Should().Be("Ready");
            record.KeyCount.Should().Be(2);
            record.OutputType.Should().Be("Csv");
            _finished.Should().BeEmpty();
        }

        [Fact]
        public async Task C19_an_old_event_that_fails_inserts_a_failed_record()
        {
            var evt = Event(OutputType.Xml);
            evt.FileName = null;

            var outcome = await _service.RunUilmExportAsync(evt);

            outcome.ErrorCode.Should().Be("UNSUPPORTED_OUTPUT_TYPE");
            _inserted.Should().ContainSingle().Which.Status.Should().Be("Failed");
        }

        [Fact]
        public async Task C18_translation_values_are_never_logged()
        {
            ArrangeRecord("InProgress");

            await _service.RunUilmExportAsync(Event(OutputType.Json));
            await _service.QueueUilmExportAsync(new UilmExportRequest { OutputType = OutputType.Json });

            _logger.Entries.Should().NotContain(e => e.Message.Contains(SecretValue) || e.Message.Contains("sig=secret"));
            _logger.Entries.Should().Contain(e => e.Message.Contains("Export ready") && e.Message.Contains("file-1"));
        }

        // ---- C6: XLF failures ----

        /// <summary>English codes only: <c>c1</c> is a placeholder code with a short code of its own.</summary>
        private void ArrangeXlfLanguages(params string[] others) =>
            _repo.Setup(r => r.GetAllLanguagesAsync(It.IsAny<string>())).ReturnsAsync(() =>
                new List<BlocksLanguage> { new() { LanguageCode = "en-US", IsDefault = true } }
                    .Concat(others.Select(code => new BlocksLanguage { LanguageCode = code })).ToList());

        private List<string> ZipEntries()
        {
            using var zip = new ZipArchive(new MemoryStream(_http.Bodies.Single()));
            return zip.Entries.Select(e => e.Name).ToList();
        }

        private string ZipEntry(string name)
        {
            using var zip = new ZipArchive(new MemoryStream(_http.Bodies.Single()));
            using var reader = new StreamReader(zip.GetEntry(name)!.Open());
            return reader.ReadToEnd();
        }

        [Fact]
        public async Task H2_xlf_with_only_the_default_language_writes_one_file_and_no_error()
        {
            ArrangeRecord("InProgress");

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["en-US"]));

            outcome.Status.Should().Be("Ready");
            ZipEntries().Should().Equal("messages.en.xlf");
        }

        [Fact]
        public async Task H2_xlf_without_a_template_zips_one_messages_file_per_selected_language()
        {
            ArrangeXlfLanguages("c1");
            ArrangeRecord("InProgress");

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["en-US", "c1"]));

            outcome.Status.Should().Be("Ready");
            ZipEntries().Should().BeEquivalentTo("messages.en.xlf", "messages.c1.xlf");
            ZipEntry("messages.en.xlf").Should().Contain("<trans-unit id=\"SAVE\" resname=\"SAVE\">").And.Contain("<trans-unit id=\"EMPTY\" resname=\"EMPTY\">");
        }

        [Fact]
        public async Task C13_generated_xlf_names_languages_sharing_a_short_code_by_their_full_codes()
        {
            ArrangeXlfLanguages("en-GB", "c1");
            ArrangeRecord("InProgress");

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["en-GB", "en-US", "c1"]));

            outcome.Status.Should().Be("Ready");
            ZipEntries().Should().BeEquivalentTo("messages.en-GB.xlf", "messages.en-US.xlf", "messages.c1.xlf");
        }

        [Fact]
        public async Task C6_a_reference_file_that_cannot_be_found_fails_with_reference_file_not_found()
        {
            ArrangeRecord("InProgress");
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>())).ReturnsAsync((FileResponse)null!);

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["de-DE"], referenceFileId: "ref-1"));

            outcome.ErrorCode.Should().Be("REFERENCE_FILE_NOT_FOUND");
            _presigns.Should().BeEmpty();
        }

        private void ArrangeTemplate(string content)
        {
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync(new FileResponse { ItemId = "ref-1", Name = "messages.xlf", Url = "https://storage.test/template" });
            _http.Download = Encoding.UTF8.GetBytes(content);
        }

        private const string Template = """
            <?xml version="1.0" encoding="utf-8"?>
            <xliff version="1.2" xmlns="urn:oasis:names:tc:xliff:document:1.2">
              <file source-language="en" original="app"><body>
                <trans-unit id="1"><source>SAVE</source><target>SAVE</target></trans-unit>
              </body></file>
            </xliff>
            """;

        [Fact]
        public async Task C6_an_invalid_template_fails_with_reference_file_invalid_and_uploads_nothing()
        {
            ArrangeRecord("InProgress");
            ArrangeTemplate("this is not xml");

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["de-DE"], referenceFileId: "ref-1"));

            outcome.ErrorCode.Should().Be("REFERENCE_FILE_INVALID");
            _presigns.Should().BeEmpty("an empty file is never reported as a success");
        }

        [Fact]
        public async Task C6_a_template_without_file_elements_fails_with_reference_file_invalid()
        {
            ArrangeRecord("InProgress");
            ArrangeTemplate("<?xml version=\"1.0\"?><xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\"></xliff>");

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["de-DE"], referenceFileId: "ref-1"));

            outcome.ErrorCode.Should().Be("REFERENCE_FILE_INVALID");
        }

        [Fact]
        public async Task C13_a_template_export_names_languages_sharing_a_short_code_by_their_full_codes()
        {
            ArrangeXlfLanguages("en-GB", "c1");
            ArrangeRecord("InProgress");
            ArrangeTemplate(Template);

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["en-GB", "en-US", "c1"], referenceFileId: "ref-1"));

            outcome.Status.Should().Be("Ready");
            ZipEntries().Should().BeEquivalentTo("messages.en-GB.xlf", "messages.en-US.xlf", "messages.c1.xlf");
        }

        private const string IdTemplate = """
            <?xml version="1.0" encoding="utf-8"?>
            <xliff version="1.2" xmlns="urn:oasis:names:tc:xliff:document:1.2">
              <file source-language="en-US" original="ng2.template"><body>
                <group id="g">
                  <trans-unit id="SAVE"><source>Store</source></trans-unit>
                </group>
                <trans-unit id="Other"><source>Other</source><target state="new">Kept as it is</target></trans-unit>
                <trans-unit id="EMPTY"><source>Empty</source></trans-unit>
              </body></file>
            </xliff>
            """;

        [Fact]
        public async Task H15_a_template_unit_takes_the_value_of_the_key_named_by_its_id_and_unmatched_units_stay()
        {
            _repo.Setup(r => r.GetUilmResourceKeysForExportAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>()))
                .ReturnsAsync(() =>
                [
                    new() { ItemId = "k2", ModuleId = "m1", KeyName = "SAVE", Resources = [new Resource { Culture = "en-US", Value = "Save <x id=\"A\"/>" }] },
                    new() { ItemId = "k3", ModuleId = "m1", KeyName = "Store", Resources = [new Resource { Culture = "en-US", Value = "matched by source" }] },
                    new() { ItemId = "k1", ModuleId = "m1", KeyName = "EMPTY", Resources = null },
                ]);
            ArrangeRecord("InProgress");
            ArrangeTemplate(IdTemplate);

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["en-US"], referenceFileId: "ref-1"));

            outcome.Status.Should().Be("Ready");
            var file = ZipEntry("messages.en.xlf");
            file.Should().Contain("<trans-unit id=\"SAVE\"><source>Store</source><target>Save <x id=\"A\" /></target></trans-unit>");
            file.Should().Contain("<target state=\"new\">Kept as it is</target>");
            file.Should().Contain("<trans-unit id=\"EMPTY\"><source>Empty</source></trans-unit>");
            file.Should().NotContain("matched by source");
            file.Should().Contain("target-language=\"en-US\"");
        }

        [Fact]
        public async Task H15_a_template_with_a_doctype_is_refused_as_invalid_and_no_entity_is_expanded()
        {
            ArrangeRecord("InProgress");
            ArrangeTemplate("<?xml version=\"1.0\"?><!DOCTYPE xliff [<!ENTITY e \"expanded\">]><xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\"><file><body><trans-unit id=\"SAVE\"><source>&e;</source></trans-unit></body></file></xliff>");

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["en-US"], referenceFileId: "ref-1"));

            outcome.ErrorCode.Should().Be("REFERENCE_FILE_INVALID");
            _presigns.Should().BeEmpty();
        }

        [Fact]
        public async Task A_valid_template_writes_one_messages_file_per_language()
        {
            ArrangeRecord("InProgress");
            ArrangeTemplate(Template);

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["de-DE"], referenceFileId: "ref-1"));

            outcome.Status.Should().Be("Ready");
            using var zip = new ZipArchive(new MemoryStream(_http.Bodies.Single()));
            zip.Entries.Select(e => e.Name).Should().Equal("messages.de.xlf");
        }

        // ---- spec F5: the reference template through the bounded reader (C13) ----

        private const long OverLimit = Localization.DomainService.Services.Import.UilmImportLimits.MaxFileBytes + 1;

        [Fact]
        public async Task F5_C13_a_template_declared_larger_than_49_MB_fails_with_reference_file_too_large_without_a_download()
        {
            ArrangeRecord("InProgress");
            ArrangeTemplate(Template);
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync(new FileResponse { ItemId = "ref-1", Name = "messages.xlf", Url = "https://storage.test/template", SizeInBytes = OverLimit });

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["de-DE"], referenceFileId: "ref-1"));

            outcome.ErrorCode.Should().Be("REFERENCE_FILE_TOO_LARGE");
            outcome.ErrorMessage.Should().Be("The XLF reference file is larger than 49 MB.");
            _http.Downloads.Should().Be(0);
            _presigns.Should().BeEmpty();
        }

        [Fact]
        public async Task F5_C13_a_template_announced_larger_than_49_MB_fails_before_its_body_is_read()
        {
            ArrangeRecord("InProgress");
            ArrangeTemplate(Template);
            using var body = new CountingStream(long.MaxValue);
            _http.DownloadResponse = () =>
            {
                var content = new StreamContent(body);
                content.Headers.ContentLength = OverLimit;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            };

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["de-DE"], referenceFileId: "ref-1"));

            outcome.ErrorCode.Should().Be("REFERENCE_FILE_TOO_LARGE");
            body.BytesRead.Should().Be(0);
            _presigns.Should().BeEmpty();
        }

        [Fact]
        public async Task F5_C13_a_template_that_streams_past_49_MB_fails_as_soon_as_the_limit_is_passed()
        {
            ArrangeRecord("InProgress");
            ArrangeTemplate(Template);
            using var body = new CountingStream(OverLimit + (10 * 1024 * 1024));
            _http.DownloadResponse = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["de-DE"], referenceFileId: "ref-1"));

            outcome.ErrorCode.Should().Be("REFERENCE_FILE_TOO_LARGE");
            body.BytesRead.Should().BeLessThan(OverLimit + (1024 * 1024), "reading stops at the limit");
            _presigns.Should().BeEmpty();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task F5_C13_a_failed_template_download_fails_with_reference_file_not_found_and_no_exception_text(bool throws)
        {
            ArrangeRecord("InProgress");
            ArrangeTemplate(Template);
            _http.DownloadResponse = () => throws
                ? throw new HttpRequestException("secret host detail")
                : new HttpResponseMessage(HttpStatusCode.Forbidden);

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["de-DE"], referenceFileId: "ref-1"));

            outcome.ErrorCode.Should().Be("REFERENCE_FILE_NOT_FOUND");
            outcome.ErrorMessage.Should().Be("The XLF reference file could not be read.");
            _presigns.Should().BeEmpty();
        }

        [Fact]
        public async Task F5_H14_the_template_is_downloaded_once_whatever_the_number_of_languages()
        {
            ArrangeRecord("InProgress");
            ArrangeTemplate(Template);

            var outcome = await _service.RunUilmExportAsync(Event(OutputType.Xlf, ["de-DE", "fr-FR", "en-US"], referenceFileId: "ref-1"));

            outcome.Status.Should().Be("Ready");
            _http.Downloads.Should().Be(1);
            using var zip = new ZipArchive(new MemoryStream(_http.Bodies.Single()));
            zip.Entries.Select(e => e.Name).Should().Equal("messages.de.xlf", "messages.fr.xlf", "messages.en.xlf");
        }

        /// <summary>A read-only body of zeros that counts what was read.</summary>
        private sealed class CountingStream(long length) : Stream
        {
            public long BytesRead { get; private set; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                var n = (int)Math.Min(count, length - BytesRead);
                Array.Clear(buffer, offset, n);
                BytesRead += n;
                return n;
            }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        // ---- §6.4 ----

        [Fact]
        public async Task H12_C11_a_single_export_is_read_with_its_effective_status()
        {
            ArrangeRecord("InProgress", DateTime.UtcNow.AddHours(-2));

            var record = await _service.GetUilmExportAsync("file-1");

            record!.Status.Should().Be("Failed");
            record.ErrorCode.Should().Be("EXPORT_TIMED_OUT");
            record.ErrorMessage.Should().Be("The export did not finish within 60 minutes.");
            (await _service.GetUilmExportAsync("missing")).Should().BeNull();
        }

        // ---- helpers ----

        private sealed class StubHandler : HttpMessageHandler
        {
            public HttpStatusCode Status { get; set; } = HttpStatusCode.Created;
            public bool Throw { get; set; }
            public byte[] Download { get; set; } = [];
            public Func<HttpResponseMessage>? DownloadResponse { get; set; }
            public int Downloads { get; private set; }
            public List<byte[]> Bodies { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.Method == HttpMethod.Get)
                {
                    Downloads++;
                    if (DownloadResponse is not null)
                    {
                        return DownloadResponse();
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Download) };
                }
                if (Throw)
                {
                    throw new HttpRequestException("connection reset");
                }
                Bodies.Add(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
                return new HttpResponseMessage(Status);
            }
        }

        internal sealed class ListLogger : ILogger<KeyManagementService>
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = [];

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (Entries)
                {
                    Entries.Add((logLevel, formatter(state, exception)));
                }
            }
        }
    }

    /// <summary>Tests that change <see cref="KeyManagementService.ExportRecordRetryDelays"/> run one at a time.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class ExportRetryDelayCollection
    {
        public const string Name = "Export record retry delays";
    }
}
