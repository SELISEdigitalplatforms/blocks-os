using FluentAssertions;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using Moq;
using Scheduler.DomainService.Services;
using Workflow.DomainService.Dtos;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// #164 C8, example 6: TriggerListener refuses to enable a listener on a Manual Trigger and writes nothing;
    /// stopping a listener and enabling one on another trigger work as before.
    /// </summary>
    public sealed class TriggerListenerManualTests : IDisposable
    {
        private const string Refusal = "A Manual Trigger does not listen for test events. Use Execute Workflow to run it.";

        private readonly Mock<IWorkflowRepository> _workflowRepository = new();
        private readonly WorkflowService _service;
        private readonly TestWorkflowMeta _storedMeta = new() { IsListening = true, UserIds = ["someone-else"] };
        private readonly WorkflowEntity _workflow;

        public TriggerListenerManualTests()
        {
            TestBlocksContext.Set("tenant-wf", "user-wf");
            _service = new WorkflowService(
                _workflowRepository.Object,
                Mock.Of<IWorkflowVersionRepository>(),
                Mock.Of<IScheduleService>(),
                Mock.Of<ILogger<WorkflowService>>(),
                Mock.Of<global::Workflow.DomainService.Actions.IActionsRepository>(),
                Mock.Of<FluentValidation.IValidator<WorkflowUpdateSettingsRequestDto>>());
            _workflow = new WorkflowEntity
            {
                TenantId = "tenant-wf",
                ItemId = "wf1",
                Name = "wf",
                Nodes =
                [
                    new NodeEntity { Id = "m1", Name = "Manual", Category = "trigger", Type = "manual", Version = "v2", Position = new Position(), Parameters = new BsonDocument() },
                    new NodeEntity { Id = "hook1", Name = "Webhook", Category = "trigger", Type = "webhook", Version = "v1", Position = new Position(), Parameters = new BsonDocument("authType", "none") },
                ],
                Edges = [],
                TestMeta = _storedMeta,
            };
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf1")).ReturnsAsync(_workflow);
            _workflowRepository.Setup(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>())).Returns(Task.CompletedTask);
        }

        public void Dispose() => TestBlocksContext.Clear();

        private Task<Blocks.Genesis.BaseMutationResponse> Listen(string triggerId, bool enable) =>
            _service.TriggerListenerAsync("tenant-wf", new TriggerListenerRequestDto { WorkflowId = "wf1", TriggerId = triggerId, EnableListener = enable });

        [Fact] // C8, example 6
        public async Task Enabling_a_listener_on_a_manual_trigger_is_refused_and_writes_nothing()
        {
            var response = await Listen("m1", enable: true);

            response.IsSuccess.Should().BeFalse();
            response.ItemId.Should().BeNull();
            response.Errors.Should().BeEquivalentTo(new Dictionary<string, string> { ["Message"] = Refusal });
            _workflowRepository.Verify(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()), Times.Never);
            _workflow.TestMeta.Should().BeSameAs(_storedMeta);
        }

        [Fact] // C8: stopping is always allowed
        public async Task Disabling_still_clears_the_test_state()
        {
            var response = await Listen("m1", enable: false);

            response.IsSuccess.Should().BeTrue();
            _workflow.TestMeta.Should().BeNull();
            _workflowRepository.Verify(r => r.UpdateWorkflowAsync(_workflow), Times.Once);
        }

        [Fact] // unchanged for the other triggers
        public async Task Enabling_a_listener_on_a_webhook_still_works()
        {
            var response = await Listen("hook1", enable: true);

            response.IsSuccess.Should().BeTrue();
            _workflow.TestMeta!.IsListening.Should().BeTrue();
            _workflow.TestMeta.ListenerTriggerNodes.Should().ContainSingle(n => n.Id == "hook1");
            _workflowRepository.Verify(r => r.UpdateWorkflowAsync(_workflow), Times.Once);
        }
    }
}
