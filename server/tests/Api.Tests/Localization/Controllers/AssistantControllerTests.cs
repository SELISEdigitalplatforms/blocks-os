using Api.Controllers.Localization;
using Localization.DomainService.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using System.Net;

namespace Api.Tests.Localization.Controllers
{
    public class AssistantControllerTests
    {
        private readonly Mock<IAssistantService> _assistantServiceMock;
        private readonly Mock<IModuleManagementService> _moduleManagementServiceMock = new();
        private readonly AssistantController _controller;

        public AssistantControllerTests()
        {
            _assistantServiceMock = new Mock<IAssistantService>();

            // Create a loose mock that allows any method calls without throwing
            _controller = new AssistantController(_assistantServiceMock.Object, _moduleManagementServiceMock.Object,
                Mock.Of<ILocalizationAiSettingsService>(), Mock.Of<Microsoft.AspNetCore.Authorization.IAuthorizationService>(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<AssistantController>.Instance)
            {
                ControllerContext = new ControllerContext()
            };
        }

        [Fact]
        public async Task GetTranslationSuggestion_WithValidRequest_ReturnsOk()
        {
            // Arrange
            var request = new SuggestLanguageRequest
            {
                SourceText = "Hello",
                DestinationLanguage = "es",
                CurrentLanguage = "en",
                ElementDetailContext = "greeting"
            };
            var expectedResponse = "Hola";

            _assistantServiceMock
                .Setup(x => x.SuggestTranslation(request))
                .ReturnsAsync(new SuggestionResult { Content = expectedResponse });

            // Act
            var result = await _controller.GetTranslationSuggestion(request);

            // Assert
            result.Should().NotBeNull();
            var objectResult = result as ObjectResult;
            objectResult.Should().NotBeNull();
            objectResult!.StatusCode.Should().Be((int)HttpStatusCode.OK);
            
            _assistantServiceMock.Verify(x => x.SuggestTranslation(request), Times.Once);
        }

        [Fact]
        public async Task GetTranslationSuggestion_ReturnsTheMissingGlossaryTranslations()
        {
            var request = new SuggestLanguageRequest { SourceText = "Open your Workspace", DestinationLanguageCode = "de-DE" };
            _assistantServiceMock.Setup(x => x.SuggestTranslation(request)).ReturnsAsync(new SuggestionResult
            {
                Content = "Öffnen Sie Ihren Workspace",
                MissingGlossaryTranslations = new List<MissingGlossaryTranslation> { new() { GlossaryId = "g1", Term = "Workspace" } }
            });

            var result = await _controller.GetTranslationSuggestion(request) as ObjectResult;

            var body = System.Text.Json.JsonSerializer.SerializeToElement(result!.Value);
            var missing = body.GetProperty("MissingGlossaryTranslations");
            missing.GetArrayLength().Should().Be(1);
            missing[0].GetProperty("GlossaryId").GetString().Should().Be("g1");
        }

        [Fact]
        public async Task GetTranslationSuggestion_WithEmptySourceText_ReturnsEmpty()
        {
            // Arrange
            var request = new SuggestLanguageRequest
            {
                SourceText = "",
                DestinationLanguage = "es",
                CurrentLanguage = "en"
            };

            _assistantServiceMock
                .Setup(x => x.SuggestTranslation(request))
                .ReturnsAsync(new SuggestionResult { Content = "" });

            // Act
            var result = await _controller.GetTranslationSuggestion(request);

            // Assert
            result.Should().NotBeNull();
            var objectResult = result as ObjectResult;
            objectResult.Should().NotBeNull();
            objectResult!.StatusCode.Should().Be((int)HttpStatusCode.OK);
        }

        [Fact]
        public async Task GetTranslationSuggestion_WhenServiceThrows_PropagatesException()
        {
            // Arrange
            var request = new SuggestLanguageRequest
            {
                SourceText = "Test",
                DestinationLanguage = "fr",
                CurrentLanguage = "en"
            };

            _assistantServiceMock
                .Setup(x => x.SuggestTranslation(request))
                .ThrowsAsync(new Exception("Translation service error"));

            // Act
            Func<Task> act = async () => await _controller.GetTranslationSuggestion(request);

            // Assert
            await act.Should().ThrowAsync<Exception>();
        }

        // SPEC10: a null body is rejected before any read or AI call.
        [Fact]
        public async Task GetTranslationSuggestion_WithNullRequest_ReturnsBadRequestAsync()
        {
            var result = await _controller.GetTranslationSuggestion(null!);

            AssertBadRequest(result, "Request", "A request body is required.");
            _moduleManagementServiceMock.Verify(x => x.ApplyModuleContextAsync(It.IsAny<SuggestLanguageRequest>()), Times.Never);
            _assistantServiceMock.Verify(x => x.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()), Times.Never);
        }

        // ---- SPEC10 input limits ----

        private static SuggestLanguageRequest ValidRequest() => new()
        {
            SourceText = "Save",
            CurrentLanguage = "English",
            DestinationLanguage = "German",
            CurrentLanguageCode = "en-US",
            DestinationLanguageCode = "de-DE",
            Temperature = 0.1
        };

        private static void AssertBadRequest(IActionResult result, string field, string message)
        {
            var badRequest = result.Should().BeOfType<BadRequestObjectResult>().Subject;
            var body = badRequest.Value.Should().BeOfType<Blocks.Genesis.BaseMutationResponse>().Subject;
            body.IsSuccess.Should().BeFalse();
            body.Errors.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>(field, message));
        }

        private void VerifyNoWork()
        {
            _moduleManagementServiceMock.Verify(x => x.ApplyModuleContextAsync(It.IsAny<SuggestLanguageRequest>()), Times.Never);
            _assistantServiceMock.Verify(x => x.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()), Times.Never);
        }

        private async Task<IActionResult> SuggestAsync(SuggestLanguageRequest request)
        {
            _assistantServiceMock.Setup(x => x.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()))
                .ReturnsAsync(new SuggestionResult { Content = "Speichern", NotSent = false });
            return await _controller.GetTranslationSuggestion(request);
        }

        [Fact]
        public async Task SPEC10_H1_a_request_within_every_limit_returns_200_with_the_existing_shapeAsync()
        {
            var request = ValidRequest();
            request.SourceText = new string('a', SuggestLanguageRequest.MaxSourceTextLength);
            request.ElementApplicationContext = new string('m', 500);
            request.CurrentLanguage = new string('l', 100);
            request.DestinationLanguage = new string('l', 100);
            request.GlossaryIds = Enumerable.Range(0, 100).Select(i => $"g{i}").ToList();
            request.Temperature = 1;

            var result = (ObjectResult)await SuggestAsync(request);

            result.StatusCode.Should().Be((int)HttpStatusCode.OK);
            var json = System.Text.Json.JsonSerializer.Serialize(result.Value,
                new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
            json.Should().Be("{\"content\":\"Speichern\",\"appliedTerms\":[],\"glossaryViolations\":[],\"missingGlossaryTranslations\":[]}",
                "NotSent is not exposed");
            _moduleManagementServiceMock.Verify(x => x.ApplyModuleContextAsync(request), Times.Once);
            _assistantServiceMock.Verify(x => x.SuggestTranslation(request), Times.Once);
        }

        [Fact]
        public async Task SPEC10_C1_a_source_text_over_5000_characters_is_rejected_without_a_module_lookup_or_AI_callAsync()
        {
            var request = ValidRequest();
            request.SourceText = new string('a', 5001);

            AssertBadRequest(await SuggestAsync(request), "SourceText", "SourceText must be at most 5000 characters.");
            VerifyNoWork();
        }

        [Theory]
        [InlineData("ElementApplicationContext", 500, "ElementApplicationContext must be at most 500 characters.")]
        [InlineData("CurrentLanguage", 100, "CurrentLanguage must be at most 100 characters.")]
        [InlineData("DestinationLanguage", 100, "DestinationLanguage must be at most 100 characters.")]
        [InlineData("GlossaryIds", 100, "Provide at most 100 glossary ids.")]
        public async Task SPEC10_C2_each_limit_accepts_its_maximum_and_rejects_one_moreAsync(string field, int limit, string message)
        {
            SuggestLanguageRequest With(int size)
            {
                var request = ValidRequest();
                switch (field)
                {
                    case "ElementApplicationContext": request.ElementApplicationContext = new string('m', size); break;
                    case "CurrentLanguage": request.CurrentLanguage = new string('l', size); break;
                    case "DestinationLanguage": request.DestinationLanguage = new string('l', size); break;
                    default: request.GlossaryIds = Enumerable.Range(0, size).Select(i => $"g{i}").ToList(); break;
                }
                return request;
            }

            var atLimit = (ObjectResult)await SuggestAsync(With(limit));
            atLimit.StatusCode.Should().Be((int)HttpStatusCode.OK);

            _assistantServiceMock.Invocations.Clear();
            _moduleManagementServiceMock.Invocations.Clear();
            AssertBadRequest(await SuggestAsync(With(limit + 1)), field, message);
            VerifyNoWork();
        }

        [Fact]
        public async Task SPEC10_C2_only_the_first_failing_field_is_reported_in_table_orderAsync()
        {
            var request = ValidRequest();
            request.SourceText = new string('a', 5001);
            request.GlossaryIds = Enumerable.Range(0, 101).Select(i => $"g{i}").ToList();
            request.Temperature = 2;

            AssertBadRequest(await SuggestAsync(request), "SourceText", "SourceText must be at most 5000 characters.");
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        [InlineData(-0.01)]
        [InlineData(1.01)]
        [InlineData(1.5)]
        public async Task SPEC10_C3_an_out_of_range_temperature_is_rejectedAsync(double temperature)
        {
            var request = ValidRequest();
            request.Temperature = temperature;

            AssertBadRequest(await SuggestAsync(request), "Temperature", "Temperature must be between 0 and 1.");
            VerifyNoWork();
        }

        [Theory]
        [InlineData(null)]
        [InlineData(0.0)]
        [InlineData(0.1)]
        [InlineData(1.0)]
        public async Task SPEC10_C3_a_missing_or_in_range_temperature_is_acceptedAsync(double? temperature)
        {
            var request = ValidRequest();
            request.Temperature = temperature;

            var result = (ObjectResult)await SuggestAsync(request);

            result.StatusCode.Should().Be((int)HttpStatusCode.OK);
        }

        [Fact]
        public async Task SPEC10_H16_a_key_context_over_1000_characters_is_acceptedAsync()
        {
            var request = ValidRequest();
            request.ElementDetailContext = new string('c', 1001);

            var result = (ObjectResult)await SuggestAsync(request);

            result.StatusCode.Should().Be((int)HttpStatusCode.OK);
            _assistantServiceMock.Verify(x => x.SuggestTranslation(request), Times.Once);
        }

        [Fact]
        public async Task GetTranslationSuggestion_WhenServiceReturnsNull_ReturnsOkWithNullContent()
        {
            var request = new SuggestLanguageRequest
            {
                SourceText = "Test",
                DestinationLanguage = "fr",
                CurrentLanguage = "en",
                ElementDetailContext = "context"
            };
            _assistantServiceMock.Setup(x => x.SuggestTranslation(request)).ReturnsAsync(new SuggestionResult());
            var result = await _controller.GetTranslationSuggestion(request);
            result.Should().NotBeNull();
            var objectResult = result as ObjectResult;
            objectResult.Should().NotBeNull();
            objectResult!.StatusCode.Should().Be((int)HttpStatusCode.OK);
        }

        [Fact]
        public async Task GetTranslationSuggestion_ReturnsContentAsAStringWithAppliedTermsAndViolationsAsSiblings()
        {
            var request = new SuggestLanguageRequest { SourceText = "Open your Workspace", DestinationLanguage = "German", CurrentLanguage = "English" };
            _assistantServiceMock.Setup(x => x.SuggestTranslation(request)).ReturnsAsync(new SuggestionResult
            {
                Content = "Öffnen Sie Ihren Arbeitsbereich",
                AppliedTerms = { new AppliedTerm { GlossaryId = "g1", Term = "Workspace", Rule = "translate", Expected = "Arbeitsbereich" } },
                GlossaryViolations = { new GlossaryViolationDto { GlossaryId = "g2", Term = "Portal", Kind = GlossaryViolationKinds.MissingKeep } }
            });

            var result = (ObjectResult)await _controller.GetTranslationSuggestion(request);
            var json = System.Text.Json.JsonSerializer.Serialize(result.Value,
                new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var root = document.RootElement;

            root.GetProperty("content").GetString().Should().Be("Öffnen Sie Ihren Arbeitsbereich");
            root.GetProperty("appliedTerms")[0].GetProperty("expected").GetString().Should().Be("Arbeitsbereich");
            root.GetProperty("glossaryViolations")[0].GetProperty("kind").GetString().Should().Be("missing-keep");
        }

        [Fact]
        public async Task GetTranslationSuggestion_WithANullResult_ReturnsEmptyArrays()
        {
            var request = new SuggestLanguageRequest { SourceText = "Hi", DestinationLanguage = "fr", CurrentLanguage = "en" };
            _assistantServiceMock.Setup(x => x.SuggestTranslation(request)).ReturnsAsync((SuggestionResult)null!);

            var result = (ObjectResult)await _controller.GetTranslationSuggestion(request);
            var json = System.Text.Json.JsonSerializer.Serialize(result.Value,
                new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });

            json.Should().Be("{\"content\":null,\"appliedTerms\":[],\"glossaryViolations\":[],\"missingGlossaryTranslations\":[]}");
        }

        [Fact]
        public async Task GetTranslationSuggestion_AppliesModuleContextBeforeSuggesting()
        {
            var request = new SuggestLanguageRequest { SourceText = "Plan", ModuleId = "mod-1" };
            var calls = new List<string>();
            _moduleManagementServiceMock.Setup(x => x.ApplyModuleContextAsync(request))
                .Callback(() => calls.Add("context"))
                .Returns(Task.CompletedTask);
            _assistantServiceMock.Setup(x => x.SuggestTranslation(request))
                .Callback(() => calls.Add("suggest"))
                .ReturnsAsync(new SuggestionResult { Content = "Tarif" });

            await _controller.GetTranslationSuggestion(request);

            calls.Should().Equal("context", "suggest");
        }
    }
}
