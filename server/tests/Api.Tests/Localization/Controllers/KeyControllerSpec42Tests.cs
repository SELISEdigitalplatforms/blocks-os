using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis;
using Api.Controllers.Localization;
using Localization.DomainService.Services;
using Localization.DomainService.Shared;
using Localization.DomainService.Validation;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Api.Tests.Localization.Controllers
{
    /// <summary>
    /// SPEC42 in the key controller: the D1 409, the 10,000 caps (C13, C14, H19), timeline validation and access
    /// (C8–C11), the bulk delete status table (H12, H13, C12) and translate queueing statuses (C15, H14).
    /// </summary>
    public class KeyControllerSpec42Tests
    {
        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
        private static readonly string[] SaveResponseFields = { "success", "errorMessage", "validationErrors", "publishErrorCode" };
        private readonly Mock<IKeyManagementService> _service = new();
        private readonly KeyController _controller;

        public KeyControllerSpec42Tests()
        {
            _controller = new KeyController(_service.Object,
                Mock.Of<IValidator<TranslateBlocksLanguageKeyRequest>>(), new TranslateBlocksLanguageKeysRequestValidator(),
                new GetKeysRequestValidator(), new DeleteKeysRequestValidator(), Mock.Of<global::Localization.DomainService.Services.Import.IUilmImportReviewService>(),
                new GetKeyTimelineRequestValidator(), new GetLocalizationTimelineRequestValidator(), new GetTimelineByOperationIdRequestValidator())
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        }

        private static (int Status, object? Body) Unwrap(IActionResult result) => result switch
        {
            ObjectResult o => (o.StatusCode ?? 200, o.Value),
            _ => throw new InvalidOperationException(result.GetType().Name)
        };

        private static (int Status, object? Body) Unwrap<T>(ActionResult<T> result) =>
            result.Result is null ? (200, result.Value) : Unwrap(result.Result);

        private static IDictionary<string, string> Errors(object? body) => ((BaseMutationResponse)body!).Errors!;

        // ---- D1 ----

        [Fact]
        public async Task C3_a_save_refused_for_a_changed_key_answers_409_KEY_CHANGED()
        {
            _service.Setup(s => s.SaveKeyAsync(It.IsAny<Key>())).ReturnsAsync(new SaveKeyResponse(string.Empty) { KeyChanged = true });

            var (status, body) = Unwrap(await _controller.Save(new Key { KeyName = "k", ModuleId = "m1", ExpectedLastUpdateDate = DateTime.UtcNow }));

            status.Should().Be(409);
            ((BaseMutationResponse)body!).IsSuccess.Should().BeFalse();
            Errors(body).Should().Equal(new Dictionary<string, string> { ["expectedLastUpdateDate"] = "KEY_CHANGED" });
        }

        [Fact]
        public async Task H5_a_saved_key_whose_publish_was_not_queued_answers_200_with_the_code()
        {
            _service.Setup(s => s.SaveKeyAsync(It.IsAny<Key>())).ReturnsAsync(new SaveKeyResponse { PublishErrorCode = "PUBLISH_NOT_QUEUED" });

            var (status, body) = Unwrap(await _controller.Save(new Key { KeyName = "k", ModuleId = "m1" }));

            status.Should().Be(200);
            var json = JsonSerializer.Serialize(body, Web);
            var node = JsonNode.Parse(json)!.AsObject();
            node["success"]!.GetValue<bool>().Should().BeTrue();
            node["publishErrorCode"]!.GetValue<string>().Should().Be("PUBLISH_NOT_QUEUED");
            node.Select(p => p.Key).Should().BeEquivalentTo(SaveResponseFields);
        }

        // ---- caps ----

        private static List<Key> Keys(int count) => Enumerable.Range(0, count).Select(i => new Key { KeyName = "k" + i, ModuleId = "m1" }).ToList();

        [Fact]
        public async Task C13_more_than_10000_keys_answer_400_TOO_MANY_KEYS_without_calling_the_service()
        {
            var (status, body) = Unwrap(await _controller.SaveKeys(Keys(10_001)));

            status.Should().Be(400);
            Errors(body).Should().Equal(new Dictionary<string, string> { ["Keys"] = "TOO_MANY_KEYS" });
            _service.Verify(s => s.SaveKeysAsync(It.IsAny<List<Key>>()), Times.Never);
        }

        [Fact]
        public async Task H19_exactly_10000_keys_are_saved_as_today()
        {
            _service.Setup(s => s.SaveKeysAsync(It.IsAny<List<Key>>())).ReturnsAsync(new ApiResponse());

            var (status, body) = Unwrap(await _controller.SaveKeys(Keys(10_000)));

            status.Should().Be(200);
            ((ApiResponse)body!).Success.Should().BeTrue();
        }

        [Fact]
        public async Task C14_more_than_10000_names_answer_400_TOO_MANY_KEYS_without_calling_the_service()
        {
            var request = new GetKeysByKeyNamesRequest { KeyNames = Enumerable.Range(0, 10_001).Select(i => "k" + i).ToArray() };

            var (status, body) = Unwrap(await _controller.GetsByKeyNames(request));

            status.Should().Be(400);
            Errors(body).Should().Equal(new Dictionary<string, string> { ["KeyNames"] = "TOO_MANY_KEYS" });
            _service.Verify(s => s.GetKeysByKeyNamesAsync(It.IsAny<GetKeysByKeyNamesRequest>()), Times.Never);
        }

        [Fact]
        public async Task H19_exactly_10000_names_are_read_as_today()
        {
            var request = new GetKeysByKeyNamesRequest { KeyNames = Enumerable.Range(0, 10_000).Select(i => "k" + i).ToArray() };
            var response = new GetKeysByKeyNamesResponse { Keys = new List<Key>() };
            _service.Setup(s => s.GetKeysByKeyNamesAsync(request)).ReturnsAsync(response);

            var (status, body) = Unwrap(await _controller.GetsByKeyNames(request));

            status.Should().Be(200);
            body.Should().BeSameAs(response);
        }

        // ---- timeline validation and access ----

        [Fact]
        public async Task C8_timeline_paging_outside_the_limits_answers_400_and_runs_no_query()
        {
            Errors(Unwrap(await _controller.GetTimeline(new GetKeyTimelineRequest { PageSize = 101 })).Body)
                .Should().Equal(new Dictionary<string, string> { ["PageSize"] = "INVALID_PAGE_SIZE" });
            Errors(Unwrap(await _controller.GetLocalizationTimeline(new GetLocalizationTimelineRequest { PageSize = 0 })).Body)
                .Should().Equal(new Dictionary<string, string> { ["PageSize"] = "INVALID_PAGE_SIZE" });
            var (status, body) = Unwrap(await _controller.GetTimelineByOperationId(new GetTimelineByOperationIdRequest { OperationId = "op1", PageNumber = 0, PageSize = 10 }));

            status.Should().Be(400);
            ((BaseMutationResponse)body!).IsSuccess.Should().BeFalse();
            Errors(body).Should().Equal(new Dictionary<string, string> { ["PageNumber"] = "INVALID_PAGE_NUMBER" });
            _service.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task C9_C11_a_sort_outside_the_allow_list_or_an_empty_operation_answers_400()
        {
            Errors(Unwrap(await _controller.GetTimeline(new GetKeyTimelineRequest { SortProperty = "Foo" })).Body)
                .Should().Equal(new Dictionary<string, string> { ["SortProperty"] = "INVALID_SORT_PROPERTY" });
            Errors(Unwrap(await _controller.GetTimelineByOperationId(new GetTimelineByOperationIdRequest { OperationId = "" })).Body)
                .Should().Equal(new Dictionary<string, string> { ["OperationId"] = "OPERATION_ID_REQUIRED" });
            _service.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task H10_H11_valid_timeline_requests_return_the_service_page()
        {
            var page = new GetKeyTimelineQueryResponse { TotalCount = 4 };
            var query = new GetKeyTimelineRequest { PageSize = 100, PageNumber = 2, SortProperty = "lastUpdateDate" };
            _service.Setup(s => s.GetKeyTimelineAsync(query)).ReturnsAsync(page);

            var (status, body) = Unwrap(await _controller.GetTimeline(query));

            status.Should().Be(200);
            body.Should().BeSameAs(page);
        }

        [Theory]
        [InlineData(nameof(KeyController.GetTimeline))]
        [InlineData(nameof(KeyController.GetLocalizationTimeline))]
        [InlineData(nameof(KeyController.GetTimelineByOperationId))]
        public void C10_every_timeline_endpoint_requires_key_gettimeline(string action)
        {
            var method = typeof(KeyController).GetMethod(action)!;

            var guard = (ProtectedEndPointAttribute?)Attribute.GetCustomAttribute(method, typeof(ProtectedEndPointAttribute));
            guard.Should().NotBeNull();
            guard!.ResourceName.Should().Be("blocks-localization::key::gettimeline");
            Attribute.GetCustomAttribute(method, typeof(AuthorizeAttribute), inherit: false)
                .Should().Match(a => a == null || a is ProtectedEndPointAttribute);
        }

        // ---- bulk delete status ----

        [Fact]
        public async Task H12_every_key_deleted_answers_200()
        {
            _service.Setup(s => s.DeleteKeysAsync(It.IsAny<DeleteKeysRequest>()))
                .ReturnsAsync(new BulkKeyActionResponse { IsSuccess = true, MatchedCount = 2, DeletedCount = 2 });

            Unwrap(await _controller.DeleteKeys(new DeleteKeysRequest { ItemIds = new List<string> { "k1", "k2" } })).Status.Should().Be(200);
        }

        [Fact]
        public async Task H13_a_partial_delete_answers_200_with_isSuccess_false()
        {
            _service.Setup(s => s.DeleteKeysAsync(It.IsAny<DeleteKeysRequest>())).ReturnsAsync(new BulkKeyActionResponse
            {
                IsSuccess = false, MatchedCount = 3, DeletedCount = 2, Errors = new Dictionary<string, string> { ["gone"] = "Key not found" }
            });

            var (status, body) = Unwrap(await _controller.DeleteKeys(new DeleteKeysRequest { ItemIds = new List<string> { "k1", "k2", "gone" } }));

            status.Should().Be(200);
            ((BulkKeyActionResponse)body!).IsSuccess.Should().BeFalse();
        }

        [Fact]
        public async Task C12_a_delete_of_nothing_answers_400()
        {
            _service.Setup(s => s.DeleteKeysAsync(It.IsAny<DeleteKeysRequest>())).ReturnsAsync(new BulkKeyActionResponse
            {
                IsSuccess = false, MatchedCount = 1, DeletedCount = 0, Errors = new Dictionary<string, string> { ["gone"] = "Key not found" }
            });

            Unwrap(await _controller.DeleteKeys(new DeleteKeysRequest { ItemIds = new List<string> { "gone" } })).Status.Should().Be(400);
        }

        // ---- translate queueing ----

        private static TranslateBlocksLanguageKeysRequest TranslateRequest() => new()
        {
            KeyIds = new List<string> { "k1" }, MessageCoRelationId = "cor", ProjectKey = "p", DefaultLanguage = "en-US"
        };

        [Fact]
        public async Task C15_nothing_queued_answers_503_QUEUE_UNAVAILABLE()
        {
            _service.Setup(s => s.SendTranslateBlocksLanguageKeysEvent(It.IsAny<TranslateBlocksLanguageKeysRequest>())).ReturnsAsync(new BulkKeyActionResponse
            {
                IsSuccess = false, MatchedCount = 2500, QueuedCount = 0, Errors = new Dictionary<string, string> { ["Target"] = "QUEUE_UNAVAILABLE" }
            });

            Unwrap(await _controller.TranslateKeys(TranslateRequest())).Status.Should().Be(503);
        }

        [Fact]
        public async Task H14_partly_queued_answers_200_with_the_queued_count()
        {
            _service.Setup(s => s.SendTranslateBlocksLanguageKeysEvent(It.IsAny<TranslateBlocksLanguageKeysRequest>())).ReturnsAsync(new BulkKeyActionResponse
            {
                IsSuccess = false, MatchedCount = 2500, QueuedCount = 2000, Errors = new Dictionary<string, string> { ["Target"] = "PARTIALLY_QUEUED" }
            });

            var (status, body) = Unwrap(await _controller.TranslateKeys(TranslateRequest()));

            status.Should().Be(200);
            ((BulkKeyActionResponse)body!).QueuedCount.Should().Be(2000);
        }
    }

    /// <summary>
    /// SPEC42 C21: the browser extension's current requests and parsing rules keep working. The parser below mirrors
    /// <c>getBulkPartialFailure</c> (blocks-uilmextention-react, src/utils/bulk-key-errors.ts): a failed body's every
    /// <c>errors</c> key except <c>MatchedCount</c> is a key id.
    /// </summary>
    public class KeyControllerExtensionCompatTests
    {
        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

        private static List<string>? ExtensionFailedKeyIds(string json)
        {
            var body = JsonNode.Parse(json)!.AsObject();
            if (body["isSuccess"]?.GetValue<bool>() != false || body["errors"] is not JsonObject errors) return null;
            return errors.Select(e => e.Key).Where(k => k != "MatchedCount").ToList();
        }

        [Fact]
        public void A_partial_delete_body_keeps_deletedCount_top_level_so_the_extension_reads_only_key_ids()
        {
            var body = new BulkKeyActionResponse
            {
                IsSuccess = false, MatchedCount = 3, DeletedCount = 2, Errors = new Dictionary<string, string> { ["gone"] = "Key not found" }
            };

            var json = JsonSerializer.Serialize(body, Web);

            ExtensionFailedKeyIds(json).Should().Equal("gone");
            JsonNode.Parse(json)!["deletedCount"]!.GetValue<long>().Should().Be(2);
        }

        [Fact]
        public void A_full_delete_body_is_not_a_failure_for_the_extension()
        {
            var json = JsonSerializer.Serialize(new BulkKeyActionResponse { IsSuccess = true, MatchedCount = 2, DeletedCount = 2 }, Web);

            ExtensionFailedKeyIds(json).Should().BeNull();
        }

        [Fact]
        public void The_extensions_save_body_without_expectedLastUpdateDate_binds_with_the_field_null()
        {
            // A tag-only save round-trips the stored key, including null resources.
            const string extensionBody = "{\"itemId\":\"k1\",\"keyName\":\"greeting\",\"moduleId\":\"m1\",\"resources\":null,"
                + "\"glossaryIds\":[\"g1\"],\"glossaryIdsOnly\":true,\"isNewKey\":false}";

            var key = JsonSerializer.Deserialize<Key>(extensionBody, Web)!;

            key.ExpectedLastUpdateDate.Should().BeNull();
            key.GlossaryIdsOnly.Should().BeTrue();
        }

        [Fact]
        public void The_extensions_timeline_pages_of_at_most_100_stay_valid()
        {
            new GetLocalizationTimelineRequestValidator().Validate(new GetLocalizationTimelineRequest { PageNumber = 1, PageSize = 100, SortProperty = "CreateDate" })
                .IsValid.Should().BeTrue();
            new GetTimelineByOperationIdRequestValidator().Validate(new GetTimelineByOperationIdRequest { OperationId = "op", PageNumber = 1, PageSize = 100 })
                .IsValid.Should().BeTrue();
        }
    }
}
