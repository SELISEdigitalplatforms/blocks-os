using Blocks.Genesis;
using Api.Controllers.Localization;
using Localization.DomainService.Services;
using Localization.DomainService.Shared;
using Localization.DomainService.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Api.Tests.Localization.Controllers
{
    public class LanguageControllerTests
    {
        private readonly Mock<ILanguageManagementService> _languageManagementServiceMock;
        private readonly LanguageController _controller;

        public LanguageControllerTests()
        {
            _languageManagementServiceMock = new Mock<ILanguageManagementService>();


            _controller = new LanguageController(
                _languageManagementServiceMock.Object
            )
            {
                ControllerContext = new ControllerContext()
            };
        }

        #region Save Tests

        [Fact]
        public async Task Save_WithValidLanguage_ReturnsSuccess()
        {
            // Arrange
            var language = new Language
            {
                LanguageName = "Spanish",
                LanguageCode = "es"
            };

            var expectedResponse = new ApiResponse { Success = true };

            _languageManagementServiceMock
                .Setup(x => x.SaveLanguageAsync(language))
                .ReturnsAsync(expectedResponse);

            // Act
            var result = await _controller.Save(language);

            // Assert
            result.Should().NotBeNull();
            result.Success.Should().BeTrue();
        }

        [Fact]
        public async Task Save_WithNullLanguage_ReturnsFailureWithoutCallingService()
        {
            var result = await _controller.Save(null);

            result.Should().NotBeNull();
            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Be("Language cannot be null.");
            _languageManagementServiceMock.Verify(x => x.SaveLanguageAsync(It.IsAny<Language>()), Times.Never);
        }

        #endregion

        #region Gets Tests

        [Fact]
        public async Task Gets_WithValidRequest_ReturnsLanguageList()
        {
            // Arrange
            var request = new GetLanguagesRequest {  };
            var expectedLanguages = new List<Language>
            {
                new Language { LanguageName = "English", LanguageCode = "en" },
                new Language { LanguageName = "Spanish", LanguageCode = "es" }
            };

            _languageManagementServiceMock
                .Setup(x => x.GetLanguagesAsync())
                .ReturnsAsync(expectedLanguages);

            // Act
            var result = await _controller.Gets();

            // Assert
            result.Should().NotBeNull();
            result.Should().HaveCount(2);
        }

        [Fact]
        public async Task Gets_WithEmptyLanguageList_ReturnsEmpty()
        {
            // Arrange
            var request = new GetLanguagesRequest {  };

            _languageManagementServiceMock
                .Setup(x => x.GetLanguagesAsync())
                .ReturnsAsync(new List<Language>());

            // Act
            var result = await _controller.Gets();

            // Assert
            result.Should().BeEmpty();
        }

        #endregion

        #region Delete Tests

        [Fact]
        public async Task Delete_WithValidLanguageName_ReturnsOk()
        {
            // Arrange
            var request = new DeleteLanguageRequest { LanguageName = "Spanish" };
            var expectedResponse = new BaseMutationResponse { IsSuccess = true };

            _languageManagementServiceMock
                .Setup(x => x.DeleteAsync(request))
                .ReturnsAsync(expectedResponse);

            // Act
            var result = await _controller.Delete(request);

            // Assert
            result.Should().BeOfType<OkObjectResult>();
        }

        [Fact]
        public async Task Delete_WithNullLanguageName_ReturnsBadRequest()
        {
            // Arrange
            var request = new DeleteLanguageRequest { LanguageName = null };

            // Act
            var result = await _controller.Delete(request);

            // Assert
            result.Should().BeOfType<BadRequestObjectResult>();
        }

        [Fact]
        public async Task Delete_WithEmptyLanguageName_ReturnsBadRequest()
        {
            // Arrange
            var request = new DeleteLanguageRequest { LanguageName = "" };

            // Act
            var result = await _controller.Delete(request);

            // Assert
            result.Should().BeOfType<BadRequestObjectResult>();
        }

        #endregion

        #region SetDefault Tests

        [Fact]
        public async Task SetDefault_WithValidLanguageName_ReturnsOk()
        {
            // Arrange
            var request = new SetDefaultLanguageRequest { LanguageName = "English" };
            var expectedResponse = new BaseMutationResponse { IsSuccess = true };

            _languageManagementServiceMock
                .Setup(x => x.SetDefaultLanguage(request))
                .ReturnsAsync(expectedResponse);

            // Act
            var result = await _controller.SetDefault(request);

            // Assert
            result.Should().BeOfType<OkObjectResult>();
        }

        [Fact]
        public async Task SetDefault_WithNullLanguageName_ReturnsBadRequest()
        {
            // Arrange
            var request = new SetDefaultLanguageRequest { LanguageName = null };

            // Act
            var result = await _controller.SetDefault(request);

            // Assert
            result.Should().BeOfType<BadRequestObjectResult>();
        }

        [Fact]
        public async Task SetDefault_WhenServiceFails_ReturnsBadRequest()
        {
            // Arrange
            var request = new SetDefaultLanguageRequest { LanguageName = "Spanish" };
            var failureResponse = new BaseMutationResponse { IsSuccess = false };

            _languageManagementServiceMock
                .Setup(x => x.SetDefaultLanguage(request))
                .ReturnsAsync(failureResponse);

            // Act
            var result = await _controller.SetDefault(request);

            // Assert
            result.Should().BeOfType<BadRequestObjectResult>();
        }

        #endregion

        [Fact]
        public async Task Gets_WithUnmappedProjectKey_ReturnsNull()
        {
            // No mock set up for this project key -> service returns default (null).
            var result = await _controller.Gets();

            result.Should().BeNull();
        }

        [Fact]
        public async Task Delete_WithNullRequest_ReturnsBadRequest()
        {
            // The null guard now returns BadRequest early instead of discarding it and
            // dereferencing the null request (which used to throw NullReferenceException).
            var result = await _controller.Delete(null);

            result.Should().BeOfType<BadRequestObjectResult>();
            _languageManagementServiceMock.Verify(x => x.DeleteAsync(It.IsAny<DeleteLanguageRequest>()), Times.Never);
        }

        [Fact]
        public async Task SetDefault_WithNullRequest_ReturnsBadRequest()
        {
            var result = await _controller.SetDefault(null);

            result.Should().BeOfType<BadRequestObjectResult>();
            _languageManagementServiceMock.Verify(x => x.SetDefaultLanguage(It.IsAny<SetDefaultLanguageRequest>()), Times.Never);
        }

        #region Default-language refusals (SPEC2 C5, C7)

        [Fact]
        public async Task Delete_TheDefaultLanguage_ReturnsBadRequestWithTheServiceError()
        {
            var request = new DeleteLanguageRequest { LanguageName = "English" };
            var refused = new BaseMutationResponse
            {
                IsSuccess = false,
                Errors = new Dictionary<string, string>
                {
                    { "languageName", "The default language cannot be deleted. Set another language as default first." }
                }
            };
            _languageManagementServiceMock.Setup(x => x.DeleteAsync(request)).ReturnsAsync(refused);

            var result = await _controller.Delete(request);

            result.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().BeSameAs(refused);
        }

        [Fact]
        public async Task SetDefault_Conflict_ReturnsBadRequestWithTheServiceError()
        {
            var request = new SetDefaultLanguageRequest { LanguageName = "German" };
            var conflict = new BaseMutationResponse
            {
                IsSuccess = false,
                Errors = new Dictionary<string, string>
                {
                    { "languageName", "The default language was changed at the same time. Reload and try again." }
                }
            };
            _languageManagementServiceMock.Setup(x => x.SetDefaultLanguage(request)).ReturnsAsync(conflict);

            var result = await _controller.SetDefault(request);

            result.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().BeSameAs(conflict);
        }

        #endregion
    }
}
