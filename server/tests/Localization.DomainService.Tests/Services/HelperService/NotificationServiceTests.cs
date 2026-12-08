using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.DTOs;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using System.Text.Json;
using Xunit;

namespace Localization.DomainService.Tests
{
    public class NotificationServiceTests
    {
        private readonly Mock<ICryptoService> _cryptoMock;
        private readonly Mock<ITenants> _tenantsMock;
        private readonly Mock<IConfiguration> _configMock;
        private readonly Mock<IHttpHelperServices> _httpHelperMock;
        private readonly NotificationService _service;

        public NotificationServiceTests()
        {
            _cryptoMock = new Mock<ICryptoService>();
            _tenantsMock = new Mock<ITenants>();
            _configMock = new Mock<IConfiguration>();
            _httpHelperMock = new Mock<IHttpHelperServices>();

            _configMock.SetupGet(c => c["RootTenantId"]).Returns("root");
            _configMock.SetupGet(c => c["NotificationServiceUrl"]).Returns("http://notify");

            _tenantsMock.Setup(t => t.GetTenantByID("root"))
                .Returns(new Tenant
                {
                    TenantSalt = "salt",
                   
                    DbConnectionString = "",
                    JwtTokenParameters = new JwtTokenParameters
                    {
                        PrivateCertificatePassword = "password",
                        IssueDate = DateTime.UtcNow
                    }
                });
            _cryptoMock.Setup(c => c.Hash("root", "salt")).Returns("hashed");

            _service = new NotificationService(_cryptoMock.Object, _tenantsMock.Object, _configMock.Object, _httpHelperMock.Object);
        }

        [Fact]
        public async Task NotifyExportEvent_ReturnsTrueOnSuccess()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((new NotificationResponse { isSuccess = true }, "ok"));

            var result = await _service.NotifyExportEvent(ExportOutcome(UilmExportStatus.Ready));

            result.Should().BeTrue();
        }

        [Fact]
        public async Task NotifyExportEvent_ReturnsFalseOnNullResponse()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(((NotificationResponse)null, "fail"));

            var result = await _service.NotifyExportEvent(ExportOutcome(UilmExportStatus.Failed));

            result.Should().BeFalse();
        }

        [Fact]
        public async Task NotifyTranslateAllEvent_UsesHashedSecret()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((new NotificationResponse { isSuccess = true }, "ok"));

            await _service.NotifyTranslateAllEvent(true, "corr", 0, 0);

            _cryptoMock.Verify(c => c.Hash("root", "salt"), Times.AtLeastOnce);
            _httpHelperMock.Verify(h => h.MakeHttpPostRequest<NotificationResponse>(
                It.IsAny<object>(),
                It.IsAny<string>(),
                It.Is<Dictionary<string, string>>(d => d["Secret"] == "hashed"),
                It.IsAny<string>(),
                It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task NotifyTranslateAllEvent_ReturnsFalseOnNullResponse()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(((NotificationResponse)null, "fail"));

            var result = await _service.NotifyTranslateAllEvent(true, "corr", 0, 0);

            result.Should().BeFalse();
        }

        [Fact]
        public async Task NotifyTranslateAllEvent_ReturnsFalseOnFailureResponse()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((new NotificationResponse { isSuccess = false }, ""));

            var result = await _service.NotifyTranslateAllEvent(true, "corr", 0, 0);

            result.Should().BeFalse();
        }

        [Fact]
        public async Task NotifyTranslateBlocksLanguageKeyEvent_ReturnsTrueOnSuccess()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((new NotificationResponse { isSuccess = true }, "ok"));

            var result = await _service.NotifyTranslateBlocksLanguageKeyEvent(true, "corr", 0, 0);

            result.Should().BeTrue();
        }

        [Fact]
        public async Task NotifyTranslateBlocksLanguageKeyEvent_ReturnsFalseOnNullResponse()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(((NotificationResponse)null, ""));

            var result = await _service.NotifyTranslateBlocksLanguageKeyEvent(true, "corr", 0, 0);

            result.Should().BeFalse();
        }

        // ---- SPEC4 H3, H4, H13: additive SkippedCount / NotTranslatedCount in the completion payload ----

        private async Task<JsonElement> SentPayloadAsync(Func<Task> notify)
        {
            object? sent = null;
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback<object, string, Dictionary<string, string>, string, string>((payload, _, _, _, _) => sent = payload)
                .ReturnsAsync((new NotificationResponse { isSuccess = true }, "ok"));

            await notify();

            var denormalized = JsonDocument.Parse(JsonSerializer.Serialize(sent)).RootElement.GetProperty("DenormalizedPayload").GetString()!;
            return JsonDocument.Parse(denormalized).RootElement.Clone();
        }

        [Fact]
        public async Task Spec4_H3_Translate_All_without_skipped_keys_keeps_the_description_and_reports_zero()
        {
            var payload = await SentPayloadAsync(() => _service.NotifyTranslateAllEvent(true, "corr", 0, 0));

            payload.EnumerateObject().Select(p => p.Name).Should().Equal("IsSuccess", "SkippedCount", "NotTranslatedCount", "title", "description");
            payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
            payload.GetProperty("SkippedCount").GetInt32().Should().Be(0);
            payload.GetProperty("NotTranslatedCount").GetInt32().Should().Be(0);
            payload.GetProperty("title").GetString().Should().Be("Translation Completed");
            payload.GetProperty("description").GetString().Should().Be("Completed translation for all keys");
        }

        [Fact]
        public async Task Spec4_H4_Example2_Translate_All_with_skipped_keys_states_them()
        {
            var payload = await SentPayloadAsync(() => _service.NotifyTranslateAllEvent(true, "corr", 1, 0));

            payload.GetProperty("SkippedCount").GetInt32().Should().Be(1);
            payload.GetProperty("description").GetString().Should()
                .Be("Completed translation for all keys; 1 keys were skipped because they changed during translation");
        }

        [Fact]
        public async Task Spec4_H13_Translate_All_with_untranslated_keys_states_them_after_the_skipped_ones()
        {
            var payload = await SentPayloadAsync(() => _service.NotifyTranslateAllEvent(true, "corr", 2, 3));

            payload.GetProperty("NotTranslatedCount").GetInt32().Should().Be(3);
            payload.GetProperty("description").GetString().Should().Be("Completed translation for all keys; 2 keys were skipped because they changed during translation"
                + "; 3 keys could not be fully translated and can be translated again");
        }

        [Fact]
        public async Task Spec4_H4_H13_key_translation_appends_the_counts_to_its_description()
        {
            var unchanged = await SentPayloadAsync(() => _service.NotifyTranslateBlocksLanguageKeyEvent(false, "corr", 0, 0));
            unchanged.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
            unchanged.GetProperty("description").GetString().Should().Be("Completed translation for specific language key");

            var payload = await SentPayloadAsync(() => _service.NotifyTranslateBlocksLanguageKeyEvent(true, "corr", 4, 1));

            payload.GetProperty("SkippedCount").GetInt32().Should().Be(4);
            payload.GetProperty("NotTranslatedCount").GetInt32().Should().Be(1);
            payload.GetProperty("title").GetString().Should().Be("Key Translation Completed");
            payload.GetProperty("description").GetString().Should().Be("Completed translation for specific language key; 4 keys were skipped because they changed during translation"
                + "; 1 keys could not be fully translated and can be translated again");
        }

        [Fact]
        public async Task NotifyEnvironmentDataMigrationEvent_ReturnsTrueOnSuccess()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((new NotificationResponse { isSuccess = true }, "ok"));

            var result = await _service.NotifyEnvironmentDataMigrationEvent(true, "corr", "proj1", "proj2");

            result.Should().BeTrue();
        }

        [Fact]
        public async Task NotifyEnvironmentDataMigrationEvent_ReturnsFalseOnNullResponse()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(((NotificationResponse)null, ""));

            var result = await _service.NotifyEnvironmentDataMigrationEvent(true, "corr", "proj1", "proj2");

            result.Should().BeFalse();
        }

        [Fact]
        public async Task NotifyEnvironmentDataMigrationEvent_ReturnsFalseOnFailure()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((new NotificationResponse { isSuccess = false }, ""));

            var result = await _service.NotifyEnvironmentDataMigrationEvent(false, "corr", "proj1", "proj2");

            result.Should().BeFalse();
        }

        [Fact]
        public async Task NotifyExtensionEvent_ReturnsTrueOnSuccess()
        {
            _tenantsMock.Setup(t => t.GetTenantByID("proj-key"))
                .Returns(new Tenant
                {
                    TenantSalt = "salt",
                    DbConnectionString = "",
                    JwtTokenParameters = new JwtTokenParameters
                    {
                        PrivateCertificatePassword = "password",
                        IssueDate = DateTime.UtcNow
                    }
                });
            _cryptoMock.Setup(c => c.Hash("proj-key", "salt")).Returns("hashed");

            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((new NotificationResponse { isSuccess = true }, "ok"));

            var result = await _service.NotifyExtensionEvent(true, "proj-key");

            result.Should().BeTrue();
        }

        [Fact]
        public async Task NotifyExtensionEvent_ReturnsFalseOnNullResponse()
        {
            _tenantsMock.Setup(t => t.GetTenantByID("proj-key"))
                .Returns(new Tenant
                {
                    TenantSalt = "salt",
                    DbConnectionString = "",
                    JwtTokenParameters = new JwtTokenParameters
                    {
                        PrivateCertificatePassword = "password",
                        IssueDate = DateTime.UtcNow
                    }
                });
            _cryptoMock.Setup(c => c.Hash("proj-key", "salt")).Returns("hashed");

            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(((NotificationResponse)null, ""));

            var result = await _service.NotifyExtensionEvent(false, "proj-key");

            result.Should().BeFalse();
        }

        [Fact]
        public async Task NotifyExportEvent_ReturnsFalseOnFailureResponse()
        {
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((new NotificationResponse { isSuccess = false }, ""));

            var result = await _service.NotifyExportEvent(ExportOutcome(UilmExportStatus.Ready));

            result.Should().BeFalse();
        }
    
        // ---- SPEC23 §6.8: the export result payload ----

        private static UilmExportOutcome ExportOutcome(string status, string? code = null) => new()
        {
            FileId = "file1",
            FileName = "uilm_xlsx_20261202093015.xlsx",
            MessageCoRelationId = "corr",
            CreatedBy = "user-7",
            Status = status,
            ErrorCode = code,
            ErrorMessage = code is null ? null : UilmExportErrorCodes.MessageFor(code),
            KeyCount = status == UilmExportStatus.Ready ? 240 : null,
        };

        private async Task<JsonElement> SendAndCapture(UilmExportOutcome outcome)
        {
            object? captured = null;
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback<object, string, Dictionary<string, string>, string, string>((body, _, _, _, _) => captured = body)
                .ReturnsAsync((new NotificationResponse { isSuccess = true }, "ok"));
            await _service.NotifyExportEvent(outcome);
            return JsonSerializer.SerializeToElement(captured);
        }

        private async Task<JsonElement> SendReviewAndCapture(bool isReady, string? code)
        {
            object? captured = null;
            _httpHelperMock.Setup(h => h.MakeHttpPostRequest<NotificationResponse>(It.IsAny<object>(), "http://notify", It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback<object, string, Dictionary<string, string>, string, string>((body, _, _, _, _) => captured = body)
                .ReturnsAsync((new NotificationResponse { isSuccess = true }, "ok"));
            (await _service.NotifyImportReviewEvent("review-1", "file-1", "user-9", isReady, code)).Should().BeTrue();
            return JsonSerializer.SerializeToElement(captured);
        }

        [Fact]
        public async Task Issue305_H2_a_ready_review_is_notified_to_its_creator_keyed_by_the_review_id()
        {
            var body = await SendReviewAndCapture(isReady: true, code: "IGNORED");

            body.GetProperty("ResponseKey").GetString().Should().Be("review-1");
            body.GetProperty("ConnectionId").GetString().Should().Be("review-1");
            body.GetProperty("ResponseValue").GetString().Should().Be("True");
            body.GetProperty("UserIds").EnumerateArray().Select(u => u.GetString()).Should().Equal("user-9");
            var message = JsonDocument.Parse(body.GetProperty("DenormalizedPayload").GetString()!).RootElement.GetProperty("Message");
            message.GetProperty("Kind").GetString().Should().Be("review");
            message.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
            message.GetProperty("ReviewId").GetString().Should().Be("review-1");
            message.GetProperty("FileId").GetString().Should().Be("file-1");
            message.GetProperty("ErrorCode").ValueKind.Should().Be(JsonValueKind.Null);
            message.GetProperty("title").GetString().Should().Be("Uilm Import Review");
            message.GetProperty("description").GetString().Should().Be("Your import file is ready to review");
        }

        [Fact]
        public async Task Issue305_C2_a_failed_review_is_notified_with_its_code()
        {
            var body = await SendReviewAndCapture(isReady: false, code: "MISSING_COLUMNS");

            body.GetProperty("ResponseValue").GetString().Should().Be("False");
            var message = JsonDocument.Parse(body.GetProperty("DenormalizedPayload").GetString()!).RootElement.GetProperty("Message");
            message.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
            message.GetProperty("ErrorCode").GetString().Should().Be("MISSING_COLUMNS");
            message.GetProperty("description").GetString().Should().Be("Your import file could not be analysed");
        }

        [Fact]
        public async Task Spec23_H2_a_ready_export_keeps_the_envelope_and_reports_the_file_and_key_count()
        {
            var body = await SendAndCapture(ExportOutcome(UilmExportStatus.Ready));

            body.GetProperty("ResponseKey").GetString().Should().Be("corr");
            body.GetProperty("ConnectionId").GetString().Should().Be("corr");
            body.GetProperty("ResponseValue").GetString().Should().Be("True");
            body.GetProperty("UserIds").EnumerateArray().Select(u => u.GetString()).Should().Equal("user-7");
            var message = JsonDocument.Parse(body.GetProperty("DenormalizedPayload").GetString()!).RootElement.GetProperty("Message");
            message.EnumerateObject().Select(p => p.Name).Should().Equal(
                "IsSuccess", "FileId", "FileName", "Status", "ErrorCode", "ErrorMessage", "KeyCount", "title", "description");
            message.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
            message.GetProperty("FileId").GetString().Should().Be("file1");
            message.GetProperty("Status").GetString().Should().Be("Ready");
            message.GetProperty("KeyCount").GetInt32().Should().Be(240);
            message.GetProperty("ErrorCode").ValueKind.Should().Be(JsonValueKind.Null);
            message.GetProperty("ErrorMessage").ValueKind.Should().Be(JsonValueKind.Null);
            message.GetProperty("title").GetString().Should().Be("Export ready");
            message.GetProperty("description").GetString().Should().Be("uilm_xlsx_20261202093015.xlsx is ready to download.");
        }

        [Fact]
        public async Task Spec23_C8_a_failed_export_reports_its_code_and_message()
        {
            var body = await SendAndCapture(ExportOutcome(UilmExportStatus.Failed, UilmExportErrorCodes.UploadFailed));

            body.GetProperty("ResponseValue").GetString().Should().Be("False");
            var message = JsonDocument.Parse(body.GetProperty("DenormalizedPayload").GetString()!).RootElement.GetProperty("Message");
            message.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
            message.GetProperty("Status").GetString().Should().Be("Failed");
            message.GetProperty("ErrorCode").GetString().Should().Be("UPLOAD_FAILED");
            message.GetProperty("ErrorMessage").GetString().Should().Be("The file could not be saved to storage. Try again.");
            message.GetProperty("KeyCount").ValueKind.Should().Be(JsonValueKind.Null);
            message.GetProperty("title").GetString().Should().Be("Export failed");
            message.GetProperty("description").GetString().Should().Be("uilm_xlsx_20261202093015.xlsx: The file could not be saved to storage. Try again.");
        }
    }
}
