using Api.Controllers.Localization;
using Blocks.Genesis;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Services;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Validation;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Api.Tests.Localization.Controllers
{
    /// <summary>SPEC20 §6.2–§6.6 and #305 §6.3: the review actions and the extended, backward compatible UilmImport.</summary>
    public sealed class KeyControllerImportReviewTests
    {
        private readonly Mock<IKeyManagementService> _keys = new();
        private readonly Mock<IUilmImportReviewService> _review = new();
        private readonly KeyController _controller;

        public KeyControllerImportReviewTests()
        {
            _controller = new KeyController(_keys.Object,
                Mock.Of<IValidator<TranslateBlocksLanguageKeyRequest>>(), Mock.Of<IValidator<TranslateBlocksLanguageKeysRequest>>(),
                new GetKeysRequestValidator(), new DeleteKeysRequestValidator(), _review.Object, new GetKeyTimelineRequestValidator(), new GetLocalizationTimelineRequestValidator(), new GetTimelineByOperationIdRequestValidator());
        }

        private static (int Status, T Body) Unwrap<T>(IActionResult result)
        {
            var objectResult = result.Should().BeAssignableTo<ObjectResult>().Subject;
            return (objectResult.StatusCode ?? 200, objectResult.Value.Should().BeAssignableTo<T>().Subject);
        }

        [Theory]
        [InlineData(nameof(KeyController.UilmImport))]
        [InlineData(nameof(KeyController.UilmImportPreviewAsync))]
        [InlineData(nameof(KeyController.UilmImportReviewKeysAsync))]
        [InlineData(nameof(KeyController.UilmImportReviewAsync))]
        [InlineData(nameof(KeyController.UilmImportOpenReviewAsync))]
        [InlineData(nameof(KeyController.UilmImportCancelReviewAsync))]
        public void C1_every_import_action_needs_the_uilmimport_permission(string action)
        {
            var method = typeof(KeyController).GetMethod(action)!;
            var attribute = method.CustomAttributes.Single(a => a.AttributeType == typeof(ProtectedEndPointAttribute));

            ((string)attribute.ConstructorArguments[0].Value!).Should().EndWith("::key::uilmimport");
            method.GetCustomAttributes(typeof(HttpPostAttribute), false).Should().ContainSingle();
        }

        [Fact]
        public async Task Issue305_the_status_and_open_review_actions_answer_with_the_status_and_body_of_the_service()
        {
            var ready = new UilmImportReviewResponse { IsSuccess = true, ReviewId = "r1", Status = "ready" };
            var missing = new UilmImportReviewResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["ReviewId"] = "REVIEW_NOT_FOUND" } };
            var request = new UilmImportReviewIdRequest { ReviewId = "r1" };
            _review.Setup(r => r.GetReviewAsync(request, It.IsAny<CancellationToken>())).ReturnsAsync(new UilmImportMutationOutcome<UilmImportReviewResponse>(200, ready));
            _review.Setup(r => r.GetOpenReviewAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new UilmImportMutationOutcome<UilmImportReviewResponse>(404, missing));

            var (status, body) = Unwrap<UilmImportReviewResponse>(await _controller.UilmImportReviewAsync(request, CancellationToken.None));
            var (openStatus, openBody) = Unwrap<UilmImportReviewResponse>(await _controller.UilmImportOpenReviewAsync(CancellationToken.None));

            (status, openStatus).Should().Be((200, 404));
            body.Should().BeSameAs(ready);
            openBody.Should().BeSameAs(missing);
        }

        [Fact]
        public async Task Issue305_cancel_answers_with_the_status_and_body_of_the_service()
        {
            var applied = new BaseMutationResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["ReviewId"] = "REVIEW_ALREADY_APPLIED" } };
            var request = new UilmImportReviewIdRequest { ReviewId = "r1" };
            _review.Setup(r => r.CancelReviewAsync(request, It.IsAny<CancellationToken>())).ReturnsAsync(new UilmImportMutationOutcome<BaseMutationResponse>(409, applied));

            var (status, body) = Unwrap<BaseMutationResponse>(await _controller.UilmImportCancelReviewAsync(request, CancellationToken.None));

            status.Should().Be(409);
            body.Should().BeSameAs(applied);
        }

        [Fact]
        public async Task The_preview_answers_with_the_status_and_body_of_the_review()
        {
            var review = new UilmImportReviewResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["FileId"] = "FILE_TOO_LARGE" } };
            var request = new UilmImportPreviewRequest { FileId = "f1" };
            _review.Setup(r => r.PreviewAsync(request, It.IsAny<CancellationToken>())).ReturnsAsync(new UilmImportMutationOutcome<UilmImportReviewResponse>(413, review));

            var (status, body) = Unwrap<UilmImportReviewResponse>(await _controller.UilmImportPreviewAsync(request, CancellationToken.None));

            status.Should().Be(413);
            body.Should().BeSameAs(review);
        }

        [Fact]
        public async Task The_review_pages_answer_with_the_status_and_body_of_the_service()
        {
            var page = new UilmImportReviewKeysResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["ReviewId"] = "REVIEW_NOT_FOUND" } };
            _review.Setup(r => r.GetReviewKeysAsync(It.IsAny<UilmImportReviewKeysRequest?>(), It.IsAny<CancellationToken>())).ReturnsAsync(new UilmImportMutationOutcome<UilmImportReviewKeysResponse>(404, page));

            var (status, body) = Unwrap<UilmImportReviewKeysResponse>(await _controller.UilmImportReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = "r" }, CancellationToken.None));

            status.Should().Be(404);
            body.Should().BeSameAs(page);
        }

        [Fact]
        public async Task H8_the_legacy_body_of_the_cli_and_the_extension_is_queued_as_before()
        {
            var request = new UilmImportRequest { FileId = "f1", MessageCoRelationId = "c1" };

            var (status, body) = Unwrap<BaseMutationResponse>(await _controller.UilmImport(request));

            status.Should().Be(200);
            body.IsSuccess.Should().BeTrue();
            _keys.Verify(k => k.SendUilmImportEvent(request), Times.Once);
            // #416 §6.5: only the file's name is checked (an .xlf needs the review); nothing else of the review service.
            _review.Verify(r => r.RefuseDirectImportAsync("f1", It.IsAny<CancellationToken>()), Times.Once);
            _review.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task C9_a_direct_xlf_import_is_refused_with_xlf_review_required_and_queues_nothing()
        {
            var request = new UilmImportRequest { FileId = " f1 ", MessageCoRelationId = "c1" };
            var refusal = new UilmImportRefusalResponse
            {
                IsSuccess = false,
                Errors = new Dictionary<string, string> { ["FileId"] = "XLF_REVIEW_REQUIRED" },
                Message = "XLF files must be imported through the import review. Start with Key/UilmImportPreview.",
            };
            _review.Setup(r => r.RefuseDirectImportAsync("f1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UilmImportMutationOutcome<UilmImportRefusalResponse>(400, refusal));

            var (status, body) = Unwrap<UilmImportRefusalResponse>(await _controller.UilmImport(request));

            status.Should().Be(400);
            body.Should().BeSameAs(refusal);
            _keys.Verify(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>()), Times.Never);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public async Task C2_a_blank_file_id_is_refused_and_no_longer_queued(string fileId)
        {
            var (status, body) = Unwrap<BaseMutationResponse>(await _controller.UilmImport(new UilmImportRequest { FileId = fileId }));
            var tooLong = Unwrap<BaseMutationResponse>(await _controller.UilmImport(new UilmImportRequest { FileId = new string('f', 129) }));

            status.Should().Be(400);
            body.Errors.Should().BeEquivalentTo(new Dictionary<string, string> { ["FileId"] = "FILE_ID_REQUIRED" });
            tooLong.Status.Should().Be(400);
            _keys.Verify(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>()), Times.Never);
        }

        [Fact]
        public async Task H7_an_import_with_a_review_is_checked_and_queued_by_the_review_service()
        {
            var request = new UilmImportRequest { FileId = "f1", ReviewId = "r1", ContentHash = "h", ReviewFingerprint = "p" };
            var conflict = new BaseMutationResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["ReviewId"] = "KEYS_CHANGED_AFTER_REVIEW" } };
            _review.Setup(r => r.ApplyAsync(request, It.IsAny<CancellationToken>())).ReturnsAsync(new UilmImportMutationOutcome<BaseMutationResponse>(409, conflict));

            var (status, body) = Unwrap<BaseMutationResponse>(await _controller.UilmImport(request));

            status.Should().Be(409);
            body.Should().BeSameAs(conflict);
            _keys.Verify(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>()), Times.Never);
        }
    }
}
