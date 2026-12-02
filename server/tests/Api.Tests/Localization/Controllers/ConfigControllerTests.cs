using Blocks.Genesis;
using Api.Controllers.Localization;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.DTOs;
using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Api.Tests.Localization.Controllers
{
    public class ConfigControllerTests
    {
        private readonly Mock<IWebHookService> _webHookServiceMock;
        private readonly ConfigController _controller;

        public ConfigControllerTests()
        {
            _webHookServiceMock = new Mock<IWebHookService>();

          
            
            _controller = new ConfigController(
                _webHookServiceMock.Object
            )
            {
                ControllerContext = new ControllerContext()
            };
        }

        [Fact]
        public async Task SaveWebHook_WithValidWebhook_ReturnsSuccess()
        {
            // Arrange
            var webhook = new SaveWebhookRequest
            {
                Url = "https://example.com/webhook",
                ContentType = "application/json",
                BlocksWebhookSecret = new SaveWebhookSecret
                {
                    Secret = "secret-123",
                    HeaderKey = "X-Webhook-Secret"
                }
            };

            var expectedResponse = new ApiResponse
            {
                Success = true,
                ErrorMessage = null
            };

            _webHookServiceMock
                .Setup(x => x.SaveWebhookAsync(webhook))
                .ReturnsAsync(expectedResponse);

            // Act
            var result = await _controller.SaveWebHook(webhook);

            // Assert
            result.Should().NotBeNull();
            result.Success.Should().BeTrue();
            _webHookServiceMock.Verify(x => x.SaveWebhookAsync(webhook), Times.Once);
        }

        [Fact]
        public async Task SaveWebHook_WhenServiceFails_ReturnsFailure()
        {
            // Arrange
            var webhook = new SaveWebhookRequest
            {
                Url = "https://example.com/webhook",
                ContentType = "application/json",
                BlocksWebhookSecret = new SaveWebhookSecret
                {
                    Secret = "secret-456",
                    HeaderKey = "X-Webhook-Secret"
                }
            };

            var failureResponse = new ApiResponse
            {
                Success = false,
                ErrorMessage = "Failed to save webhook"
            };

            _webHookServiceMock
                .Setup(x => x.SaveWebhookAsync(webhook))
                .ReturnsAsync(failureResponse);

            // Act
            var result = await _controller.SaveWebHook(webhook);

            // Assert
            result.Should().NotBeNull();
            result.Success.Should().BeFalse();
        }

        [Fact]
        public async Task SaveWebHook_WhenServiceThrows_PropagatesException()
        {
            // Arrange
            var webhook = new SaveWebhookRequest
            {
                Url = "https://example.com/webhook",
                ContentType = "application/json",
                BlocksWebhookSecret = new SaveWebhookSecret
                {
                    Secret = "secret-789",
                    HeaderKey = "X-Webhook-Secret"
                }
            };

            _webHookServiceMock
                .Setup(x => x.SaveWebhookAsync(webhook))
                .ThrowsAsync(new Exception("Database error"));

            // Act
            Func<Task> act = async () => await _controller.SaveWebHook(webhook);

            // Assert
            await act.Should().ThrowAsync<Exception>();
        }

        [Fact]
        public async Task SaveWebHook_WithMultipleWebhooks_CallsServiceMultipleTimes()
        {
            // Arrange
            var webhook1 = new SaveWebhookRequest
            {
                Url = "https://example1.com/webhook",
                ContentType = "application/json",
                BlocksWebhookSecret = new SaveWebhookSecret { Secret = "sec1", HeaderKey = "X-Key1" }
            };

            var webhook2 = new SaveWebhookRequest
            {
                Url = "https://example2.com/webhook",
                ContentType = "application/json",
                BlocksWebhookSecret = new SaveWebhookSecret { Secret = "sec2", HeaderKey = "X-Key2" }
            };

            var response = new ApiResponse { Success = true };

            _webHookServiceMock
                .Setup(x => x.SaveWebhookAsync(It.IsAny<SaveWebhookRequest>()))
                .ReturnsAsync(response);

            // Act
            var result1 = await _controller.SaveWebHook(webhook1);
            var result2 = await _controller.SaveWebHook(webhook2);

            //Assert
            result1.Success.Should().BeTrue();
            result2.Success.Should().BeTrue();
            _webHookServiceMock.Verify(x => x.SaveWebhookAsync(It.IsAny<SaveWebhookRequest>()), Times.Exactly(2));
        }

        private static WebhookConfigResponse Masked() => new()
        {
            ItemId = "w1",
            Url = "https://example.com/webhook",
            ContentType = "application/json",
            BlocksWebhookSecret = new WebhookSecretView { HeaderKey = "h", Secret = WebhookConfigResponse.Mask },
            HasSecret = true,
        };

        [Fact]
        public async Task GetWebHookForCurrentTenant_ReturnsTheMaskedResponseFromService()
        {
            var webhook = Masked();
            _webHookServiceMock.Setup(x => x.GetWebhookAsync()).ReturnsAsync(webhook);

            var result = await _controller.GetWebHookForCurrentTenant();

            result.Should().BeSameAs(webhook);
        }

        [Fact]
#pragma warning disable CS0618 // exercising the obsolete alias on purpose
        public async Task GetWebHook_And_GetCloudWebHook_ReturnTheSameMaskedResponse()
        {
            var webhook = Masked();
            _webHookServiceMock.Setup(x => x.GetWebhookAsync()).ReturnsAsync(webhook);

            (await _controller.GetWebHook()).Should().BeSameAs(webhook);
            (await _controller.GetCloudWebHook()).Should().BeSameAs(webhook);

            _webHookServiceMock.Verify(x => x.GetWebhookAsync(), Times.Exactly(2));
        }
#pragma warning restore CS0618

        [Theory]
        [InlineData(nameof(ConfigController.GetWebHookForCurrentTenant))]
        [InlineData("GetCloudWebHook")]
        [InlineData(nameof(ConfigController.GetWebHook))]
        [InlineData(nameof(ConfigController.SaveWebHook))]
        public void Every_webhook_action_needs_the_save_webhook_permission(string action)
        {
            var method = typeof(ConfigController).GetMethod(action)!;

            method.GetCustomAttribute<ProtectedEndPointAttribute>()!.ResourceName
                .Should().Be("blocks-localization::config::savewebhook");
            // ProtectedEndPoint is itself an AuthorizeAttribute; no plain [Authorize] may remain beside it.
            method.GetCustomAttributes<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
                .Should().ContainSingle().Which.Should().BeOfType<ProtectedEndPointAttribute>();
            method.ReturnType.ToString().Should().NotContain("BlocksWebhook", "the stored entity carries the secret");
        }

        [Fact]
        public async Task SaveWebHook_WithNullWebhook_ReturnsFailureWithoutCallingService()
        {
            var result = await _controller.SaveWebHook(null);

            result.Should().NotBeNull();
            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Be("Webhook cannot be null.");
            _webHookServiceMock.Verify(x => x.SaveWebhookAsync(It.IsAny<SaveWebhookRequest>()), Times.Never);
        }
    }
}
