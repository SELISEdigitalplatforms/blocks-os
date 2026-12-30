using Api.Controllers.Localization;
using Blocks.Genesis;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Api.Tests.Localization.Controllers
{
    /// <summary>SPEC40: the <c>Glossary/History</c> and <c>Glossary/Restore</c> routes, gates and response bodies.</summary>
    public class GlossaryHistoryControllerTests
    {
        private readonly Mock<IGlossaryHistoryService> _service = new();
        private readonly GlossaryHistoryController _controller;

        public GlossaryHistoryControllerTests()
        {
            _controller = new GlossaryHistoryController(_service.Object) { ControllerContext = new ControllerContext() };
        }

        private static BaseMutationResponse Body(IActionResult result) =>
            (BaseMutationResponse)((ObjectResult)result).Value!;

        [Fact]
        public void Routes_are_Glossary_History_and_Glossary_Restore()
        {
            typeof(GlossaryHistoryController).GetCustomAttributes(typeof(RouteAttribute), false).Cast<RouteAttribute>()
                .Single().Template.Should().Be("Glossary/[action]");
            typeof(GlossaryHistoryController).GetMethod(nameof(GlossaryHistoryController.History))!
                .GetCustomAttributes(typeof(HttpGetAttribute), false).Should().ContainSingle();
            typeof(GlossaryHistoryController).GetMethod(nameof(GlossaryHistoryController.Restore))!
                .GetCustomAttributes(typeof(HttpPostAttribute), false).Should().ContainSingle();
        }

        [Fact]
        public void History_has_the_same_gate_as_Get_and_Restore_needs_the_save_permission()
        {
            typeof(GlossaryHistoryController).GetMethod(nameof(GlossaryHistoryController.History))!
                .GetCustomAttributes(typeof(AuthorizeAttribute), false).Should().ContainSingle();
            typeof(GlossaryController).GetMethod(nameof(GlossaryController.Get))!
                .GetCustomAttributes(typeof(AuthorizeAttribute), false).Should().ContainSingle();

            typeof(GlossaryHistoryController).GetMethod(nameof(GlossaryHistoryController.Restore))!.CustomAttributes
                .Single(a => a.AttributeType.Name == "ProtectedEndPointAttribute")
                .ConstructorArguments[0].Value.Should().Be("blocks-localization::glossary::save");
        }

        [Fact]
        public async Task History_returns_the_page_of_a_valid_query()
        {
            var page = new GetGlossaryHistoryResponse { TotalCount = 1 };
            GlossaryHistoryQuery? asked = null;
            _service.Setup(s => s.GetHistoryAsync(It.IsAny<GlossaryHistoryQuery>())).Callback<GlossaryHistoryQuery>(q => asked = q).ReturnsAsync(page);

            var result = await _controller.History(new GetGlossaryHistoryRequest
            {
                GlossaryId = "g1",
                Actions = new List<string> { "moduleadded", "Updated" },
                PageSize = 50,
                From = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
            });

            result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeSameAs(page);
            asked!.GlossaryId.Should().Be("g1");
            asked.Actions.Should().Equal(GlossaryHistoryActions.ModuleAdded, GlossaryHistoryActions.Updated);
            asked.PageSize.Should().Be(50);
        }

        [Theory]
        [InlineData(51, 0)]
        [InlineData(0, 0)]
        [InlineData(20, -1)]
        public async Task C12_Example5_an_invalid_page_is_a_400_without_a_query(int pageSize, int pageNumber)
        {
            var result = await _controller.History(new GetGlossaryHistoryRequest { PageSize = pageSize, PageNumber = pageNumber });

            result.Should().BeOfType<BadRequestObjectResult>();
            Body(result).IsSuccess.Should().BeFalse();
            Body(result).Errors.Should().Equal(new Dictionary<string, string> { { "PageSize", "PageSize must be between 1 and 50, and PageNumber 0 or more." } });
            _service.Verify(s => s.GetHistoryAsync(It.IsAny<GlossaryHistoryQuery>()), Times.Never);
        }

        [Fact]
        public async Task C12_an_unknown_action_is_named_trimmed_to_50_characters()
        {
            var value = "  " + new string('x', 60) + " ";

            var result = await _controller.History(new GetGlossaryHistoryRequest { Actions = new List<string> { "created", value } });

            Body(result).Errors.Should().Equal(new Dictionary<string, string> { { "Actions", $"Unknown action: {new string('x', 50)}." } });
            _service.Verify(s => s.GetHistoryAsync(It.IsAny<GlossaryHistoryQuery>()), Times.Never);
        }

        [Fact]
        public async Task C12_From_after_To_is_a_400()
        {
            var result = await _controller.History(new GetGlossaryHistoryRequest
            {
                From = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
                To = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
            });

            Body(result).Errors.Should().Equal(new Dictionary<string, string> { { "CreateDate", "From must be on or before To." } });
            _service.Verify(s => s.GetHistoryAsync(It.IsAny<GlossaryHistoryQuery>()), Times.Never);
        }

        [Fact]
        public async Task Restore_success_is_the_Save_response()
        {
            _service.Setup(s => s.RestoreAsync(It.IsAny<RestoreGlossaryRequest>())).ReturnsAsync(RestoreGlossaryResult.Restored());

            var result = await _controller.Restore(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 });

            result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<ApiResponse>().Which.Success.Should().BeTrue();
        }

        [Fact]
        public async Task C5_a_missing_entry_is_a_404_naming_HistoryItemId()
        {
            _service.Setup(s => s.RestoreAsync(It.IsAny<RestoreGlossaryRequest>())).ReturnsAsync(
                new RestoreGlossaryResult(RestoreGlossaryOutcome.NotFound, new Dictionary<string, string> { { "HistoryItemId", "History entry not found." } }));

            var result = await _controller.Restore(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 });

            result.Should().BeOfType<NotFoundObjectResult>();
            Body(result).Should().BeEquivalentTo(new BaseMutationResponse
            {
                IsSuccess = false,
                Errors = new Dictionary<string, string> { { "HistoryItemId", "History entry not found." } }
            });
        }

        [Fact]
        public async Task Example4_a_refused_restore_is_a_400_with_its_error()
        {
            _service.Setup(s => s.RestoreAsync(It.IsAny<RestoreGlossaryRequest>())).ReturnsAsync(
                new RestoreGlossaryResult(RestoreGlossaryOutcome.Invalid, new Dictionary<string, string> { { "Version", "This glossary was changed by someone else. Reload and try again." } }));

            var result = await _controller.Restore(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 3 });

            result.Should().BeOfType<BadRequestObjectResult>();
            Body(result).Errors.Should().ContainKey("Version");
        }
    }
}
