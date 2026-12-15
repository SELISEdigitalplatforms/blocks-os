using Blocks.Genesis;
using System.Threading;
using System.Threading.Tasks;
using Configuration.DomainService.Actions;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Configuration.DomainService.Tests.Webhooks
{
    public class ActionsServiceTests
    {
        private readonly Mock<IActionsRepository> _repository = new();

        private ActionsService Service() => new(_repository.Object, NullLogger<ActionsService>.Instance);

        private static readonly ActionDefinition Catalog = new() { Name = "iam.user.created", Label = "Created", Service = "iam" };

        [Fact]
        public async Task Update_Enable_SendsTheCatalogEntryAndOnlyTheNamedFlag()
        {
            _repository.Setup(r => r.GetCatalogAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Catalog]);

            var outcome = await Service().UpdateAsync(new UpdateActionRequest { Name = "iam.user.created", Target = "WebHook", Enabled = true }, CancellationToken.None);

            outcome.IsOk.Should().BeTrue();
            _repository.Verify(r => r.EnableAsync(Catalog, "Webhook", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Update_Disable_CallsDisableOnly()
        {
            _repository.Setup(r => r.GetCatalogAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Catalog]);

            var outcome = await Service().UpdateAsync(new UpdateActionRequest { Name = "iam.user.created", Target = "function", Enabled = false }, CancellationToken.None);

            outcome.IsOk.Should().BeTrue();
            _repository.Verify(r => r.DisableAsync("iam.user.created", "Function", false, It.IsAny<CancellationToken>()), Times.Once);
            _repository.Verify(r => r.EnableAsync(It.IsAny<ActionDefinition>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Update_RefusesAMissingCatalog_AndANameNotInIt()
        {
            var service = Service();
            var request = new UpdateActionRequest { Name = "iam.user.created", Target = "workflow", Enabled = true };

            (await service.UpdateAsync(request, CancellationToken.None)).ErrorCode.Should().Be(ActionErrorCodes.ActionsNotSeeded);

            _repository.Setup(r => r.GetCatalogAsync(It.IsAny<CancellationToken>())).ReturnsAsync([new ActionDefinition { Name = "other" }]);
            (await service.UpdateAsync(request, CancellationToken.None)).ErrorCode.Should().Be(ActionErrorCodes.ActionNotFound);
            _repository.Verify(r => r.EnableAsync(It.IsAny<ActionDefinition>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        private static readonly ActionDefinition FunctionAction = new() { Name = "fn.order.created", Label = "Order created", Service = "function", Workflow = true };

        [Fact]
        public async Task Gets_ListsTheCatalogAndTheTenantsFunctionActions()
        {
            _repository.Setup(r => r.GetCatalogAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Catalog]);
            _repository.Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([FunctionAction]);

            var views = await Service().GetsAsync(CancellationToken.None);

            views.Select(v => v.Name).Should().Equal("iam.user.created", "fn.order.created");
            views[1].Should().Match<ActionView>(v => v.Service == "function" && v.Workflow && v.Label == "Order created");
        }

        [Fact]
        public async Task Update_FunctionAction_UsesTheTenantEntry_AndKeepsItWhenSwitchedOff()
        {
            _repository.Setup(r => r.GetAsync("fn.order.created", It.IsAny<CancellationToken>())).ReturnsAsync(FunctionAction);

            var outcome = await Service().UpdateAsync(new UpdateActionRequest { Name = "fn.order.created", Target = "workflow", Enabled = false }, CancellationToken.None);

            outcome.IsOk.Should().BeTrue();
            _repository.Verify(r => r.DisableAsync("fn.order.created", "Workflow", true, It.IsAny<CancellationToken>()), Times.Once);
            _repository.Verify(r => r.GetCatalogAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Update_UnknownFunctionAction_IsNotFound()
        {
            var outcome = await Service().UpdateAsync(new UpdateActionRequest { Name = "fn.never.declared", Target = "workflow", Enabled = true }, CancellationToken.None);

            outcome.ErrorCode.Should().Be(ActionErrorCodes.ActionNotFound);
            _repository.Verify(r => r.EnableAsync(It.IsAny<ActionDefinition>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Update_RefusesAnUnknownTarget_WithoutWriting()
        {
            var outcome = await Service().UpdateAsync(new UpdateActionRequest { Name = "iam.user.created", Target = "email", Enabled = true }, CancellationToken.None);

            outcome.ErrorCode.Should().Be(ActionErrorCodes.InvalidTarget);
            _repository.Verify(r => r.GetCatalogAsync(It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}
