using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using Workflow.DomainService.Events;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Nodes.TriggerManualV2;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using Workflow.DomainService.Utils;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// #164 C16, H2, H15 through the real engine: a queued test run that starts at a Manual Trigger with its pin
    /// data in Input outputs every pinned item (the engine's pin post-process only replaces items one for one),
    /// an unpinned one outputs one <c>{}</c> item, and the node's pin data is never changed.
    /// </summary>
    public class ManualTriggerRunPathTests
    {
        private sealed record Harness(WorkflowEngineService Engine, NodeEntity Manual, List<WorkflowItemExecutionEntity> Items);

        private static Harness Build(BsonArray? pinData)
        {
            var manual = new NodeEntity
            {
                Id = "m1", Name = "Manual", Category = LogicConstants.TriggerCategory, Type = LogicConstants.ManualTriggerNodeType,
                Version = "v2", Position = new Position(), Parameters = new BsonDocument(), PinData = pinData,
            };
            var execution = new WorkflowExecutionEntity
            {
                Id = "exec-1",
                TenantId = "t1",
                WorkflowId = "wf",
                WorkflowName = "wf",
                ExecutionMode = WorkflowExecutionMode.Test,
                Status = WorkflowExecutionStatus.Queued,
                TriggerMetadata = new TriggerMetadata { TriggerNodeId = "m1", TriggerType = "manual", TriggerData = pinData == null ? new BsonArray() : (BsonArray)pinData.DeepClone() },
                WorkflowSnapshot = new WorkflowEntity
                {
                    TenantId = "t1",
                    Nodes = [manual],
                    Edges = [],
                    TestMeta = new TestWorkflowMeta { UserIds = ["user-1"] },
                },
            };
            // As ManualRunAsync queues it: the pin data (a copy) is the run's Input.
            execution.Context[LogicConstants.ExecutionInputKey] = execution.TriggerMetadata.TriggerData;
            execution.ActiveNodeIds.Add("m1");

            var items = new List<WorkflowItemExecutionEntity>();
            var repository = new Mock<IWorkflowExecutionRepository> { DefaultValue = DefaultValue.Empty };
            repository.Setup(r => r.GetByIdAsync("exec-1", "t1")).ReturnsAsync(execution);
            repository.Setup(r => r.GetItemsByNodeIdsAsync(It.IsAny<string>(), It.IsAny<List<Dictionary<string, string>>>(), It.IsAny<string>()))
                .ReturnsAsync(new List<WorkflowItemExecutionEntity>());
            repository.Setup(r => r.TryAddFirstNodeExecutionAsync("exec-1", "t1", It.IsAny<NodeExecutionEntity>())).ReturnsAsync(true);
            repository.Setup(r => r.TryAddNodeExecutionAsync("exec-1", "t1", It.IsAny<NodeExecutionEntity>())).ReturnsAsync(true);
            repository.Setup(r => r.AddItemsAsync(It.IsAny<string>(), It.IsAny<List<WorkflowItemExecutionEntity>>()))
                .Callback((string _, List<WorkflowItemExecutionEntity> added) => items.AddRange(added))
                .Returns(Task.CompletedTask);

            var engine = new WorkflowEngineService(repository.Object, [new TriggerManualV2Node()], Mock.Of<IMessageClient>(),
                NullLogger<WorkflowEngineService>.Instance, Mock.Of<IWorkflowNotificationService>(),
                Mock.Of<IServiceProvider>(), new WorkflowExecutionLogger(NullLogger<WorkflowExecutionLogger>.Instance));
            return new Harness(engine, manual, items);
        }

        private static AddExcuationNodeEvent Event() =>
            new() { TenantId = "t1", WorkflowId = "wf", WorkflowExecutionId = "exec-1", NodeId = "m1" };

        [Fact] // C16, H2
        public async Task A_pinned_manual_node_outputs_every_pinned_item_and_its_pin_data_is_unchanged()
        {
            var pin = new BsonArray { new BsonDocument("a", 1), new BsonDocument("a", 2) };
            var h = Build((BsonArray)pin.DeepClone());

            await h.Engine.RunNodeAsync(Event());

            h.Items.Should().HaveCount(2);
            h.Items.Select(i => i.Data.Output["a"].AsInt32).Should().Equal(1, 2);
            h.Items.Should().OnlyContain(i => i.Data.Parameters == new BsonDocument());
            h.Manual.PinData.Should().Equal(pin.Values);
        }

        [Fact] // H1, H15, C16
        public async Task An_unpinned_manual_node_outputs_one_empty_item_and_writes_no_pin_data()
        {
            var h = Build(pinData: null);

            await h.Engine.RunNodeInProcessAsync(Event());

            h.Items.Should().ContainSingle().Which.Data.Output.Should().Be(new BsonDocument());
            h.Manual.PinData.Should().BeNull();
        }
    }
}
