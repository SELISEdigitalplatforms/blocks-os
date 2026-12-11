using System.Text;
using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp.Actions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Workflow.DomainService.Actions;

namespace Functions.DomainService.Tests
{
    /// <summary>
    /// The Action trigger for functions: tenant from the message's context, the action checked, the Function switch
    /// re-checked, then the tenant inbox; nothing is ever thrown.
    /// </summary>
    public sealed class FunctionActionTriggerTests : IDisposable
    {
        private const string Tenant = "tenant-1";
        private const string ActionName = "iam.user.created";
        private const string EventId = "evt_0123456789abcdef0123456789abcdef";

        private readonly Mock<IFunctionAppActionRouter> _router = new();
        private readonly Mock<IActionsRepository> _actions = new();

        public FunctionActionTriggerTests()
        {
            SetContext(Tenant);
            Switch(function: true);
        }

        public void Dispose() => BlocksContext.SetContext(null, false);

        private static void SetContext(string? tenant) => BlocksContext.SetContext(
            tenant is null ? null : BlocksContext.Create(tenant, [], string.Empty, false, string.Empty, string.Empty, DateTime.MinValue, string.Empty, [], string.Empty, string.Empty, string.Empty, string.Empty, tenant), tenant is not null);

        private void Switch(bool function) =>
            _actions.Setup(a => a.FindAsync(ActionName, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ActionDefinition { Name = ActionName, Function = function });

        private FunctionAppActionTrigger Trigger() => new(_router.Object, _actions.Object, NullLogger<FunctionAppActionTrigger>.Instance);

        private static BlocksAction Action(string id = EventId, string name = ActionName, string data = """{"userId":"u-1"}""") => new()
        {
            Id = id,
            Action = name,
            Time = new DateTime(2026, 11, 4, 9, 20, 0, DateTimeKind.Utc),
            DataJson = data,
        };

        private void Routed(Times times) =>
            _router.Verify(r => r.RouteAsync(Tenant, It.IsAny<BlocksAction>(), It.IsAny<CancellationToken>()), times);

        [Fact]
        public async Task A_valid_action_with_the_switch_on_goes_to_the_tenant_inbox()
        {
            await Trigger().StartAsync(Action());

            _router.Verify(r => r.RouteAsync(Tenant, It.Is<BlocksAction>(a => a.Id == EventId), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task The_switch_turned_off_after_sending_drops_the_action()
        {
            Switch(function: false);

            await Trigger().StartAsync(Action());

            Routed(Times.Never());
        }

        [Fact]
        public async Task An_action_missing_from_the_tenant_list_is_dropped()
        {
            _actions.Setup(a => a.FindAsync(ActionName, It.IsAny<CancellationToken>())).ReturnsAsync((ActionDefinition?)null);

            await Trigger().StartAsync(Action());

            Routed(Times.Never());
        }

        [Fact]
        public async Task No_tenant_in_the_context_drops_the_action()
        {
            SetContext(null);

            await Trigger().StartAsync(Action());

            _router.Verify(r => r.RouteAsync(It.IsAny<string>(), It.IsAny<BlocksAction>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData("", ActionName)]
        [InlineData(EventId, "Not A Name")]
        [InlineData(EventId, "")]
        public async Task An_invalid_id_or_name_is_dropped(string id, string name)
        {
            await Trigger().StartAsync(Action(id, name));

            Routed(Times.Never());
        }

        [Theory]
        [InlineData("iam.user.mfa_changed")]
        [InlineData("fn.order.created")]
        public async Task Blocks_and_function_action_names_of_the_shared_rule_are_routed(string name)
        {
            _actions.Setup(a => a.FindAsync(name, It.IsAny<CancellationToken>())).ReturnsAsync(new ActionDefinition { Name = name, Function = true });

            await Trigger().StartAsync(Action(name: name));

            Routed(Times.Once());
        }

        [Fact]
        public async Task Data_over_the_size_limit_is_dropped()
        {
            var data = "\"" + new string('a', FunctionAppActionTrigger.MaxPayloadBytes) + "\"";
            Encoding.UTF8.GetByteCount(data).Should().BeGreaterThan(FunctionAppActionTrigger.MaxPayloadBytes);

            await Trigger().StartAsync(Action(data: data));

            Routed(Times.Never());
        }

        [Fact]
        public async Task An_empty_message_is_dropped_without_throwing()
        {
            var act = () => Trigger().StartAsync(null!);

            await act.Should().NotThrowAsync();
            Routed(Times.Never());
        }

        [Fact]
        public async Task A_router_failure_is_logged_never_thrown()
        {
            _router.Setup(r => r.RouteAsync(It.IsAny<string>(), It.IsAny<BlocksAction>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("redis"));

            var act = () => Trigger().StartAsync(Action());

            await act.Should().NotThrowAsync();
        }
    }
}
