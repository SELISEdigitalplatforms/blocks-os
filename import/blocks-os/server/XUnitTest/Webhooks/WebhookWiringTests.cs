using Blocks.Genesis;
using BlocksOs.Api.Controllers;
using Configuration.DomainService.Shared.Services;
using Configuration.DomainService.Shared.Utilities;
using Configuration.DomainService.Webhooks;
using DomainService.Shared;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace XUnitTest.Webhooks
{
    public class WebhookWiringTests
    {
        [Theory]
        [InlineData(OutcomeStatus.BadRequest, 400)]
        [InlineData(OutcomeStatus.NotFound, 404)]
        [InlineData(OutcomeStatus.Conflict, 409)]
        public void RefusedOutcome_MapsToItsStatus_WithTheErrorCode(OutcomeStatus status, int httpStatus)
        {
            var result = new ProbeController().ToActionResult(new ServiceOutcome<bool>(status, false, "SOME_CODE"));

            var objectResult = result.Result.Should().BeOfType<ObjectResult>().Subject;
            objectResult.StatusCode.Should().Be(httpStatus);
            objectResult.Value.Should().BeOfType<BaseResponse>().Which.Errors![ServiceOutcomeResults.ErrorCodeKey].Should().Be("SOME_CODE");
        }

        private sealed class ProbeController : ControllerBase
        {
        }
    }
}
