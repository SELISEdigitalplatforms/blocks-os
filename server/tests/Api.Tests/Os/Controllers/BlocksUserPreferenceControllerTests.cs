using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using Api.Controllers.Os;
using Identifier.DomainService.Preference;
using Identifier.DomainService.Preference.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace Api.Tests.Os.Controllers
{
    public class BlocksUserPreferenceControllerTests
    {
        private readonly Mock<IBlocksUserPreferenceService> _service = new();
        private BlocksUserPreferenceController Controller() => new(_service.Object);

        [Fact]
        public async Task Get_ReturnsOkWithTheValue()
        {
            var response = new GetBlocksUserPreferenceResponse { IsSuccess = true, Key = BlocksUserPreferenceKeys.SidebarLayout, Value = "{}" };
            _service.Setup(s => s.GetAsync(It.IsAny<GetBlocksUserPreferenceRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(response);

            var result = await Controller().Get(new GetBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout }, CancellationToken.None);

            result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeSameAs(response);
        }

        [Fact]
        public async Task Get_ReturnsBadRequestForARejectedKey()
        {
            _service.Setup(s => s.GetAsync(It.IsAny<GetBlocksUserPreferenceRequest>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new GetBlocksUserPreferenceResponse { IsSuccess = false });

            var result = await Controller().Get(new GetBlocksUserPreferenceRequest { Key = "nope" }, CancellationToken.None);

            result.Should().BeOfType<BadRequestObjectResult>();
        }

        [Fact]
        public async Task Save_MapsTheServiceOutcomeToOkOrBadRequest()
        {
            var request = new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = "{}" };
            _service.SetupSequence(s => s.SaveAsync(request, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new BaseResponse { IsSuccess = true })
                    .ReturnsAsync(new BaseResponse { IsSuccess = false, Errors = new Dictionary<string, string> { { "Value", "bad" } } });

            (await Controller().Save(request, CancellationToken.None)).Should().BeOfType<OkObjectResult>();
            (await Controller().Save(request, CancellationToken.None)).Should().BeOfType<BadRequestObjectResult>();
        }
    }
}
