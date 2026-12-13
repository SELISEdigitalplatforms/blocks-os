using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Api.Composition.Localization;
using Api.Controllers.Localization;
using Blocks.Genesis;
using FluentAssertions;
using Localization.DomainService.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;

namespace Api.Tests.Localization.Controllers
{
    /// <summary>
    /// Spec #375 §6.3: the three AI model actions. The flag answers 404 before anything else (C1), the POST checks the
    /// permission in code before validating (C4, C5, B2), and no response carries an endpoint, key or version (C8).
    /// </summary>
    public class AssistantControllerAiSettingsTests
    {
        private const string Allowed = "f33b30ce-87e0-41fd-b88c-4914af0ea383";

        private readonly Mock<ILocalizationAiSettingsService> _settings = new(MockBehavior.Strict);
        private readonly RecordingAuthorization _authorization = new();
        private readonly ListLogger _logger = new();
        private readonly DefaultHttpContext _httpContext = new();
        private readonly AssistantController _controller;

        public AssistantControllerAiSettingsTests()
        {
            _httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", "u1") }, "Test"));
            _controller = new AssistantController(Mock.Of<IAssistantService>(MockBehavior.Strict), Mock.Of<IModuleManagementService>(MockBehavior.Strict),
                _settings.Object, _authorization, _logger)
            {
                ControllerContext = new ControllerContext { HttpContext = _httpContext }
            };
        }

        /// <summary>Records each permission check and the resource item present while it ran.</summary>
        private sealed class RecordingAuthorization : IAuthorizationService
        {
            public bool Permit { get; set; } = true;
            public Exception? Throw { get; set; }
            public List<(string Policy, object? Resource)> Calls { get; } = new();

            public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) =>
                throw new NotSupportedException();

            public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
            {
                Calls.Add((policyName, ((HttpContext)resource!).Items[LocalizationPermissionCheck.ResourceItemKey]));
                if (Throw != null) throw Throw;
                return Task.FromResult(Permit ? AuthorizationResult.Success() : AuthorizationResult.Failed());
            }
        }

        private sealed class ListLogger : ILogger<AssistantController>
        {
            public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                Entries.Add((logLevel, formatter(state, exception), exception));
        }

        /// <summary>Posts <paramref name="request"/> as JSON (null: no body), as the client does.</summary>
        internal Task<IActionResult> Save(SaveLocalizationAiSettingsRequest? request) =>
            SaveRaw(request == null ? "" : JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        internal Task<IActionResult> SaveRaw(string body)
        {
            _httpContext.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body));
            _httpContext.Request.ContentType = "application/json";
            return _controller.SaveSettings();
        }

        private void FlagIs(bool enabled) => _settings.SetupGet(s => s.SelectionEnabled).Returns(enabled);

        private static void AssertEmpty(IActionResult result, int status)
        {
            var content = result.Should().BeOfType<ContentResult>().Subject;
            content.StatusCode.Should().Be(status);
            content.Content.Should().BeNull();
        }

        private static string Json(IActionResult result) =>
            JsonSerializer.Serialize(((ObjectResult)result).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        private static void AssertBadRequest(IActionResult result, string field, string message)
        {
            var badRequest = result.Should().BeOfType<BadRequestObjectResult>().Subject;
            var body = badRequest.Value.Should().BeOfType<BaseMutationResponse>().Subject;
            body.IsSuccess.Should().BeFalse();
            body.Errors.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>(field, message));
        }

        // ---- C1: flag off is 404 before anything else ----

        [Fact]
        public async Task C1_Q2_while_selection_is_off_all_three_answer_404_with_an_empty_body_and_no_other_work()
        {
            FlagIs(false);

            AssertEmpty(await _controller.Models(), StatusCodes.Status404NotFound);
            AssertEmpty(await _controller.GetSettings(), StatusCodes.Status404NotFound);
            AssertEmpty(await Save(new SaveLocalizationAiSettingsRequest { ModelId = Allowed }), StatusCodes.Status404NotFound);
            AssertEmpty(await Save(null), StatusCodes.Status404NotFound);

            _authorization.Calls.Should().BeEmpty("the flag is checked before the permission");
            _settings.VerifyGet(s => s.SelectionEnabled, Times.Exactly(4));
            _settings.VerifyNoOtherCalls();
        }

        // ---- C4, C5: permission in code ----

        [Fact]
        public async Task C4_a_caller_without_savesettings_gets_403_and_nothing_is_written()
        {
            FlagIs(true);
            _authorization.Permit = false;

            var result = await Save(new SaveLocalizationAiSettingsRequest { ModelId = Allowed });

            AssertEmpty(result, StatusCodes.Status403Forbidden);
            _authorization.Calls.Should().Equal(("Protected", (object?)"blocks-localization::assistant::savesettings"));
            _httpContext.Items.Should().NotContainKey(LocalizationPermissionCheck.ResourceItemKey);
            _settings.Verify(s => s.SaveAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            _settings.Verify(s => s.CanSave(It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task B2_without_the_permission_an_invalid_body_still_gets_403_not_400()
        {
            FlagIs(true);
            _authorization.Permit = false;

            AssertEmpty(await Save(null), StatusCodes.Status403Forbidden);
            AssertEmpty(await Save(new SaveLocalizationAiSettingsRequest { ModelId = "not-allowed" }), StatusCodes.Status403Forbidden);
        }

        [Fact]
        public async Task C5_a_throwing_permission_lookup_gives_403_and_one_warning_with_the_exception_type_only()
        {
            FlagIs(true);
            _authorization.Throw = new InvalidOperationException("mongodb://secret-host/permissions");

            var result = await Save(new SaveLocalizationAiSettingsRequest { ModelId = Allowed });

            AssertEmpty(result, StatusCodes.Status403Forbidden);
            _logger.Entries.Should().ContainSingle();
            var (level, message, exception) = _logger.Entries[0];
            level.Should().Be(LogLevel.Warning);
            message.Should().Contain("InvalidOperationException").And.NotContain("secret-host");
            exception.Should().BeNull("only the type is logged");
            _httpContext.Items.Should().NotContainKey(LocalizationPermissionCheck.ResourceItemKey);
            _settings.Verify(s => s.SaveAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task A_permission_lookup_cancelled_by_the_callers_abort_is_not_turned_into_403()
        {
            FlagIs(true);
            _httpContext.RequestAborted = new CancellationToken(canceled: true);
            _authorization.Throw = new OperationCanceledException();

            await this.Invoking(t => t.Save(new SaveLocalizationAiSettingsRequest { ModelId = Allowed }))
                .Should().ThrowAsync<OperationCanceledException>();
            _httpContext.Items.Should().NotContainKey(LocalizationPermissionCheck.ResourceItemKey);
        }

        [Fact]
        public async Task A_cancellation_inside_the_lookup_that_is_not_the_callers_abort_is_403()
        {
            FlagIs(true);
            _authorization.Throw = new TaskCanceledException("permission lookup timed out");

            AssertEmpty(await Save(new SaveLocalizationAiSettingsRequest { ModelId = Allowed }), StatusCodes.Status403Forbidden);
            _logger.Entries.Should().ContainSingle().Which.Message.Should().Contain("TaskCanceledException");
        }

        [Theory]
        [InlineData("{not json")]
        [InlineData("{\"modelId\":5}")]
        [InlineData("[1,2]")]
        public async Task C1_B2_a_malformed_body_is_still_404_while_off_and_403_without_the_permission(string body)
        {
            FlagIs(false);
            AssertEmpty(await SaveRaw(body), StatusCodes.Status404NotFound);

            FlagIs(true);
            _authorization.Permit = false;
            AssertEmpty(await SaveRaw(body), StatusCodes.Status403Forbidden);

            _authorization.Permit = true;
            AssertBadRequest(await SaveRaw(body), "Request", "The request body is not valid JSON.");
            _settings.Verify(s => s.SaveAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData("null")]
        public async Task C6_an_empty_or_null_body_is_400_Request(string body)
        {
            FlagIs(true);

            AssertBadRequest(await SaveRaw(body), "Request", "A request body is required.");
        }

        [Fact]
        public async Task Other_body_properties_are_ignored()
        {
            FlagIs(true);
            _settings.Setup(s => s.CanSave(Allowed)).Returns(true);
            _settings.Setup(s => s.SaveAsync(Allowed, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

            (await SaveRaw("{\"ModelId\":\"" + Allowed + "\",\"projectKey\":\"other\"}")).Should().BeOfType<OkObjectResult>();
        }

        // ---- C6: validation after the permission ----

        [Fact]
        public async Task C6_a_missing_body_is_400_Request()
        {
            FlagIs(true);

            AssertBadRequest(await Save(null), "Request", "A request body is required.");
            _settings.Verify(s => s.SaveAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task C6_a_model_that_is_not_allowed_is_400_ModelId_and_nothing_is_written()
        {
            FlagIs(true);
            _settings.Setup(s => s.CanSave("m2")).Returns(false);

            AssertBadRequest(await Save(new SaveLocalizationAiSettingsRequest { ModelId = "m2" }),
                "ModelId", "This model is not allowed.");
            _settings.Verify(s => s.SaveAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        // ---- H1 to H4: 200 shapes ----

        [Fact]
        public async Task H3_an_allowed_model_is_saved_and_200_isSuccess_true_is_returned()
        {
            FlagIs(true);
            _settings.Setup(s => s.CanSave(Allowed)).Returns(true);
            _settings.Setup(s => s.SaveAsync(Allowed, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

            var result = await Save(new SaveLocalizationAiSettingsRequest { ModelId = Allowed });

            result.Should().BeOfType<OkObjectResult>();
            Json(result).Should().Be("{\"isSuccess\":true}");
            _settings.Verify(s => s.SaveAsync(Allowed, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task H4_a_null_model_saves_the_default()
        {
            FlagIs(true);
            _settings.Setup(s => s.CanSave(null)).Returns(true);
            _settings.Setup(s => s.SaveAsync(null, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

            (await Save(new SaveLocalizationAiSettingsRequest())).Should().BeOfType<OkObjectResult>();
            _settings.Verify(s => s.SaveAsync(null, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task H1_C8_models_are_listed_with_id_name_and_isDefault_only()
        {
            FlagIs(true);
            _settings.Setup(s => s.GetModelsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new LocalizationAiModel(Allowed, "GPT-4o Mini", true) });

            var result = await _controller.Models();

            result.Should().BeOfType<OkObjectResult>();
            Json(result).Should().Be($"[{{\"id\":\"{Allowed}\",\"name\":\"GPT-4o Mini\",\"isDefault\":true}}]");
            _authorization.Calls.Should().BeEmpty("any signed-in user may read");
        }

        [Fact]
        public async Task H2_C8_the_settings_have_the_documented_fields_only()
        {
            FlagIs(true);
            var at = new DateTime(2026, 12, 13, 18, 0, 0, DateTimeKind.Utc);
            _settings.Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LocalizationAiProjectSettingsView("m0", false, Allowed, "u1", at));

            var result = await _controller.GetSettings();

            Json(result).Should().Be(
                $"{{\"modelId\":\"m0\",\"isAllowed\":false,\"defaultModelId\":\"{Allowed}\",\"updatedBy\":\"u1\",\"updatedDate\":\"2026-12-13T18:00:00Z\"}}");
            _authorization.Calls.Should().BeEmpty();
        }

        [Fact]
        public async Task B5_a_store_failure_is_not_caught()
        {
            FlagIs(true);
            _settings.Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

            await _controller.Invoking(c => c.GetSettings()).Should().ThrowAsync<TimeoutException>();
        }

        // ---- C7 and routes (attribute reflection) ----

        [Theory]
        [InlineData(nameof(AssistantController.Models), "Models", "GET")]
        [InlineData(nameof(AssistantController.GetSettings), "Settings", "GET")]
        [InlineData(nameof(AssistantController.SaveSettings), "Settings", "POST")]
        public void C7_each_action_requires_authentication_and_has_its_route(string method, string action, string verb)
        {
            var info = typeof(AssistantController).GetMethod(method)!;

            info.GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
            info.GetCustomAttribute<ProtectedEndPointAttribute>().Should().BeNull("the permission is checked in code, after the flag");
            (info.GetCustomAttribute<ActionNameAttribute>()?.Name ?? info.Name).Should().Be(action);
            info.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().SelectMany(a => a.HttpMethods).Should().Equal(verb);
        }

        [Fact]
        public void The_permission_name_is_the_localization_savesettings_resource()
        {
            AssistantController.SaveSettingsPermission.Should().Be("blocks-localization::assistant::savesettings");
        }
    }
}
