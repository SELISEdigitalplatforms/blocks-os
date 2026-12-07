using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using Workflow.DomainService.Dtos;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using Workflow.DomainService.Utils;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// Execute step below a Manual Trigger (#164 §6.4): it runs at once and never listens. The start trigger is the
    /// request's <c>TriggerNodeId</c>, else the source run's trigger when it is above the node, else the first
    /// Manual Trigger above in saved node order. A Manual Trigger starts with its pin data or nothing.
    /// </summary>
    public sealed class ManualStepExecuteTests : IDisposable
    {
        private const string Tenant = "tenant-1";

        private readonly Mock<IWorkflowRepository> _workflows = new();
        private readonly Mock<IWorkflowExecutionRepository> _executions = new();
        private readonly Mock<IWorkflowEngineService> _engine = new();
        private readonly WorkflowExecutionService _sut;
        private readonly List<WorkflowExecutionEntity> _created = new();
        private WorkflowExecutionEntity? _saved;
        private string? _startedAt;
        private BsonValue? _inputWhenTheEngineRan;
        private List<NodeEntity> _ancestors = new();

        public ManualStepExecuteTests()
        {
            TestBlocksContext.Set(Tenant, "user-1");
            _executions.Setup(r => r.CreateAsync(It.IsAny<WorkflowExecutionEntity>()))
                .Callback((WorkflowExecutionEntity e) => _created.Add(e))
                .ReturnsAsync((WorkflowExecutionEntity e) => e);
            _executions.Setup(r => r.UpdateAsync(It.IsAny<WorkflowExecutionEntity>()))
                .Callback((WorkflowExecutionEntity e) => _saved = e)
                .Returns(Task.CompletedTask);
            _engine.Setup(e => e.GetTopologicalAncestorsAndTarget(It.IsAny<WorkflowEntity>(), It.IsAny<string>()))
                .Returns(() => _ancestors);
            _engine.Setup(e => e.ExecuteStepNodeAsync(Tenant, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
                .Callback((string _, string _, string trigger, string _, string? _) =>
                {
                    _startedAt = trigger;
                    _inputWhenTheEngineRan = _saved?.Context.GetValue(LogicConstants.ExecutionInputKey, BsonNull.Value);
                })
                .ReturnsAsync(() => _saved);

            _sut = new WorkflowExecutionService(
                new WorkflowExecutionStores(_workflows.Object, _executions.Object, Mock.Of<IWorkflowVersionRepository>()),
                Mock.Of<IMessageClient>(),
                NullLogger<WorkflowExecutionService>.Instance,
                _engine.Object,
                Mock.Of<IWorkflowNotificationService>(),
                new WorkflowExecutionLogger(NullLogger<WorkflowExecutionLogger>.Instance),
                new WorkflowTriggerAccess(Mock.Of<IWorkflowAuthService>(), Mock.Of<IDelegationGrantFactory>(), Mock.Of<IInProcessGrantReleaser>(), Mock.Of<IWebhookIntake>()));
        }

        public void Dispose() => TestBlocksContext.Clear();

        // ---- fixtures: saved order mA, mB, hook, set1 ----

        private static readonly BsonArray Pin = new() { new BsonDocument("p", 1), new BsonDocument("p", 2) };
        private static readonly BsonArray SourceData = new() { new BsonDocument("fromSource", true) };

        private static NodeEntity Node(string id, string type, string category = LogicConstants.TriggerCategory, BsonArray? pin = null) => new()
        {
            Id = id, Name = id, Category = category, Type = type, Version = "v2",
            Position = new Position(), Parameters = new BsonDocument(), PinData = pin,
        };

        private WorkflowEntity Saved(BsonArray? manualAPin = null, BsonArray? hookPin = null)
        {
            var workflow = new WorkflowEntity
            {
                TenantId = Tenant, ItemId = "wf1", Name = "Orders", Edges = [],
                Nodes =
                [
                    Node("mA", LogicConstants.ManualTriggerNodeType, pin: manualAPin),
                    Node("mB", LogicConstants.ManualTriggerNodeType),
                    Node("hook", "webhook", pin: hookPin),
                    Node("set1", "setfield", "transform"),
                ],
            };
            _workflows.Setup(r => r.GetWorkflowAsync(Tenant, "wf1")).ReturnsAsync(workflow);
            return workflow;
        }

        /// <summary>The engine's ancestry of the target, in its own (topological) order.</summary>
        private void Above(WorkflowEntity workflow, params string[] ids) =>
            _ancestors = ids.Select(id => workflow.Nodes.Single(n => n.Id == id)).ToList();

        private void SourceRun(string triggerNodeId) =>
            _executions.Setup(r => r.GetByIdAsync("src-1", Tenant)).ReturnsAsync(new WorkflowExecutionEntity
            {
                Id = "src-1", TenantId = Tenant, WorkflowId = "wf1", WorkflowName = "Orders",
                TriggerMetadata = new TriggerMetadata { TriggerNodeId = triggerNodeId, TriggerType = "webhook", TriggerData = SourceData },
                WorkflowSnapshot = new WorkflowEntity { TenantId = Tenant, Nodes = [], Edges = [] },
            });

        private Task<StepExecuteResponseDto> Step(string nodeId, string? sourceExecutionId = null, string? triggerNodeId = null) =>
            _sut.StepExecuteAsync(Tenant, new StepExecuteRequestDto
            {
                WorkflowId = "wf1", NodeId = nodeId, SourceExecutionId = sourceExecutionId, TriggerNodeId = triggerNodeId,
            });

        private void ShouldHaveRunAtOnceFrom(StepExecuteResponseDto response, string triggerNodeId)
        {
            response.IsSuccess.Should().BeTrue();
            response.Code.Should().NotBe("101");
            response.ItemId.Should().Be(_created.Single().Id);
            _startedAt.Should().Be(triggerNodeId);
            _created.Single().TriggerMetadata.TriggerNodeId.Should().Be(triggerNodeId);
            _created.Single().ActiveNodeIds.Should().Equal(triggerNodeId);
            // Performance contract 3: no listener is persisted.
            _workflows.Verify(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()), Times.Never);
        }

        // ---- tests ----

        [Fact] // H13, example 5
        public async Task Below_two_manual_triggers_it_runs_at_once_from_the_first_in_saved_order()
        {
            var workflow = Saved();
            Above(workflow, "mB", "mA", "set1");

            var response = await Step("set1");

            ShouldHaveRunAtOnceFrom(response, "mA");
            _created.Single().TriggerMetadata.TriggerType.Should().Be("manual");
            _inputWhenTheEngineRan!.AsBsonArray.Should().BeEmpty();
            // Today's step run path: the snapshot's TestMeta stops at the target and reaches the caller.
            _created.Single().WorkflowSnapshot.TestMeta!.CompletionNodeId.Should().Be("set1");
            _created.Single().WorkflowSnapshot.TestMeta!.UserIds.Should().Equal("user-1");
        }

        [Fact] // H14, C12, example 5
        public async Task A_source_run_whose_trigger_is_above_starts_from_that_trigger_without_its_data()
        {
            var workflow = Saved();
            Above(workflow, "mA", "mB", "set1");
            SourceRun("mB");

            var response = await Step("set1", sourceExecutionId: "src-1");

            ShouldHaveRunAtOnceFrom(response, "mB");
            _created.Single().TriggerMetadata.TriggerData.Should().BeEmpty();
            _inputWhenTheEngineRan!.AsBsonArray.Should().BeEmpty();
        }

        [Fact] // H14
        public async Task The_requested_trigger_node_wins()
        {
            var workflow = Saved();
            Above(workflow, "mA", "mB", "set1");
            SourceRun("mA");

            var response = await Step("set1", sourceExecutionId: "src-1", triggerNodeId: "mB");

            ShouldHaveRunAtOnceFrom(response, "mB");
        }

        [Fact] // H14: validated as today
        public async Task A_requested_trigger_that_is_neither_above_nor_the_source_runs_trigger_is_refused()
        {
            var workflow = Saved();
            Above(workflow, "mA", "set1");

            var response = await Step("set1", triggerNodeId: "hook");

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().BeEquivalentTo(new Dictionary<string, string> { ["Message"] = "Trigger node not found in ancestors" });
            _created.Should().BeEmpty();
            _workflows.Verify(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()), Times.Never);
        }

        [Fact] // C12
        public async Task A_source_run_whose_trigger_is_not_above_falls_back_to_the_first_manual_trigger()
        {
            var workflow = Saved(manualAPin: (BsonArray)Pin.DeepClone());
            Above(workflow, "mB", "mA", "set1");
            SourceRun("hook");

            var response = await Step("set1", sourceExecutionId: "src-1");

            ShouldHaveRunAtOnceFrom(response, "mA");
            _created.Single().TriggerMetadata.TriggerData.Should().Equal(Pin.Values);
            _created.Single().TriggerMetadata.TriggerData.Should().NotContain(SourceData[0]);
        }

        [Fact] // H15, unpinned
        public async Task Step_on_an_unpinned_manual_trigger_runs_it_with_no_input()
        {
            var workflow = Saved();
            Above(workflow, "mA");

            var response = await Step("mA");

            ShouldHaveRunAtOnceFrom(response, "mA");
            _inputWhenTheEngineRan!.AsBsonArray.Should().BeEmpty();
        }

        [Fact] // H15, pinned
        public async Task Step_on_a_pinned_manual_trigger_runs_it_with_a_copy_of_its_pin_data()
        {
            var workflow = Saved(manualAPin: (BsonArray)Pin.DeepClone());
            Above(workflow, "mA");

            var response = await Step("mA");

            ShouldHaveRunAtOnceFrom(response, "mA");
            _inputWhenTheEngineRan!.AsBsonArray.Should().Equal(Pin.Values);
            _created.Single().TriggerMetadata.TriggerData.Should().NotBeSameAs(workflow.Nodes[0].PinData);
            workflow.Nodes[0].PinData.Should().Equal(Pin.Values);
        }

        [Fact] // §6.4: a chosen trigger that is not manual keeps today's trigger data (its pin data here)
        public async Task A_requested_pinned_webhook_above_a_manual_trigger_starts_with_its_pin_data()
        {
            var workflow = Saved(hookPin: new BsonArray { new BsonDocument("h", 1) });
            Above(workflow, "mA", "hook", "set1");

            var response = await Step("set1", triggerNodeId: "hook");

            ShouldHaveRunAtOnceFrom(response, "hook");
            _created.Single().TriggerMetadata.TriggerType.Should().Be("webhook");
            _inputWhenTheEngineRan!.AsBsonArray.Should().Equal((new BsonArray { new BsonDocument("h", 1) }).Values);
        }

        [Fact] // C13: with no manual trigger above, an unpinned webhook still listens as before
        public async Task Without_a_manual_trigger_above_the_listen_path_is_unchanged()
        {
            var workflow = Saved();
            Above(workflow, "hook", "set1");

            var response = await Step("set1");

            response.IsSuccess.Should().BeTrue();
            response.Code.Should().Be("101");
            _created.Should().BeEmpty();
            _workflows.Verify(r => r.UpdateWorkflowAsync(It.Is<WorkflowEntity>(w => w.TestMeta!.IsListening)), Times.Once);
        }
    }
}
