using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Api.Composition.Os;
using Api.Controllers.Os;
using Blocks.Genesis;
using Blocks.Hosting.Routing;
using Configuration.DomainService.Mail.RequestModel;
using Configuration.DomainService.Mail.Services;
using Configuration.DomainService.Organizations;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Moq;

namespace Api.Tests.Os.Controllers
{
    /// <summary>blocks-os-net-react#225 §6: <c>POST Mail/SetProjectFallback</c>.</summary>
    public class MailDefaultsControllerTests
    {
        private readonly Mock<IMailConfigurationService> _service = new();
        private MailDefaultsController Controller() => new(_service.Object);

        [Fact]
        public async Task SetProjectFallback_Success_ReturnsOkWithTheEnvelope()
        {
            var success = MailConfigurationMutationResult.Success("g1");
            _service.Setup(s => s.SetProjectFallbackAsync(
                        It.Is<SetProjectFallbackRequest>(r => r.ConfigurationId == "g1" && r.IsProjectFallback == true),
                        It.IsAny<CancellationToken>()))
                    .ReturnsAsync(success);

            var result = await Controller().SetProjectFallback(new SetProjectFallbackRequest { ConfigurationId = "g1", IsProjectFallback = true });

            var body = result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<BaseMutationResponse>().Subject;
            body.IsSuccess.Should().BeTrue();
            body.ItemId.Should().Be("g1");
            body.Errors.Should().BeNull();
        }

        [Fact]
        public async Task SetProjectFallback_FieldError_IsBadRequestWithTheErrors()
        {
            _service.Setup(s => s.SetProjectFallbackAsync(It.IsAny<SetProjectFallbackRequest>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(MailConfigurationMutationResult.Invalid("ConfigurationId", "An inbound configuration can't be the project default"));

            var result = await Controller().SetProjectFallback(new SetProjectFallbackRequest { ConfigurationId = "in1", IsProjectFallback = true });

            var body = result.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().BeOfType<BaseMutationResponse>().Subject;
            body.IsSuccess.Should().BeFalse();
            body.Errors.Should().Equal(new Dictionary<string, string> { ["ConfigurationId"] = "An inbound configuration can't be the project default" });
        }

        [Fact]
        public async Task SetProjectFallback_MissingFields_ArePassedToTheServiceWhichChecksThemAfterTheConfinedCheck()
        {
            _service.Setup(s => s.SetProjectFallbackAsync(It.IsAny<SetProjectFallbackRequest>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(MailConfigurationMutationResult.Invalid("ConfigurationId", "Invalid or missing ConfigurationId"));

            var result = await Controller().SetProjectFallback(new SetProjectFallbackRequest());

            result.Should().BeOfType<BadRequestObjectResult>();
            _service.Verify(s => s.SetProjectFallbackAsync(It.IsAny<SetProjectFallbackRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public void SetProjectFallback_IsAPostUnderTheMailRoute()
        {
            typeof(MailDefaultsController).GetCustomAttributes<RouteAttribute>().Select(a => a.Template).Should().Equal("Mail/[action]");
            typeof(MailDefaultsController).GetCustomAttribute<ApiControllerAttribute>().Should().NotBeNull();
            typeof(MailDefaultsController).GetMethod(nameof(MailDefaultsController.SetProjectFallback))!
                .GetCustomAttribute<HttpPostAttribute>().Should().NotBeNull();
        }

        [Fact]
        public void SetProjectFallback_IsProtectedByTheMailSavePermission()
        {
            typeof(MailDefaultsController).GetMethod(nameof(MailDefaultsController.SetProjectFallback))!
                .GetCustomAttributes<ProtectedEndPointAttribute>()
                .Select(a => a.ResourceName)
                .Should().Equal("blocks-os::mail::save");
        }

        [Fact]
        public void AConfinedCaller_GetsThe403OfTheOsOrganizationFilter()
        {
            // C1: the controller is an os controller, so OsFiltersConvention adds the organization filter, which
            // answers the service's refusal with 403.
            AreaRouteConvention.AreaFromNamespace(typeof(MailDefaultsController).Namespace).Should().Be(Areas.Os);
            OsFiltersConvention.FilterTypes.Should().Contain(typeof(OrganizationAccessDeniedExceptionFilter));

            var context = new ExceptionContext(
                new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()),
                new List<IFilterMetadata>())
            {
                Exception = new OrganizationAccessDeniedException()
            };
            new OrganizationAccessDeniedExceptionFilter().OnException(context);

            context.Result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        }
    }
}
