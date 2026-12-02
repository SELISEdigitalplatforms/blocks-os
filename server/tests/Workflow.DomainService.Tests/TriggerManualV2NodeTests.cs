using FluentAssertions;
using MongoDB.Bson;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Nodes.TriggerManualV2;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// Manual Trigger executor (#164 §6.1): one empty item when the run's Input is missing or empty (H1), one item
    /// per Input element otherwise (H2). Its parameters never reach the output.
    /// </summary>
    public class TriggerManualV2NodeTests
    {
        private static NodeExecutionContext Context(BsonDocument workflowContext, BsonDocument? parameters = null) => new()
        {
            WorkflowExecutionId = "exec-1",
            TenantId = "tenant-1",
            Parameters = parameters ?? new BsonDocument(),
            InputItems = new List<WorkflowItemExecutionEntity>(),
            IterationCount = 0,
            WorkflowContext = workflowContext,
        };

        private static void ShouldBeOneEmptyItem(NodeExecutionResult result)
        {
            result.IsSuccess.Should().BeTrue();
            var item = result.OutputItems.Should().ContainSingle().Subject;
            item.Data.Input.Should().Be(new BsonDocument());
            item.Data.Output.Should().Be(new BsonDocument());
            item.Data.Parameters.Should().Be(new BsonDocument());
            item.Branch.Should().Be("source");
            item.ParentItemIds.Should().BeNull();
        }

        [Fact] // H1
        public async Task Empty_Input_outputs_one_empty_item()
        {
            var result = await new TriggerManualV2Node().RunAsync(Context(new BsonDocument("Input", new BsonArray())));

            ShouldBeOneEmptyItem(result);
        }

        [Fact] // H1
        public async Task Missing_Input_outputs_one_empty_item()
        {
            var result = await new TriggerManualV2Node().RunAsync(Context(new BsonDocument()));

            ShouldBeOneEmptyItem(result);
        }

        [Fact] // H1
        public async Task Non_array_Input_outputs_one_empty_item()
        {
            var result = await new TriggerManualV2Node().RunAsync(Context(new BsonDocument("Input", BsonNull.Value)));

            ShouldBeOneEmptyItem(result);
        }

        [Fact] // H2
        public async Task Two_Input_items_give_two_output_items_in_order_with_empty_parameters()
        {
            var input = new BsonArray { new BsonDocument("a", 1), new BsonDocument("a", 2) };
            // Stored parameters are always {} (Sanitize); even if some reach the run, they are not output.
            var context = Context(new BsonDocument("Input", input), new BsonDocument("authType", "none"));

            var result = await new TriggerManualV2Node().RunAsync(context);

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Should().HaveCount(2);
            result.OutputItems.Select(i => i.Data.Output["a"].AsInt32).Should().Equal(1, 2);
            result.OutputItems.Select(i => i.Data.Input["a"].AsInt32).Should().Equal(1, 2);
            result.OutputItems.Should().OnlyContain(i => i.Data.Parameters == new BsonDocument() && i.Branch == "source");
        }

        [Fact]
        public async Task An_Input_element_that_is_not_an_object_fails_the_node_with_an_error_item()
        {
            var result = await new TriggerManualV2Node().RunAsync(Context(new BsonDocument("Input", new BsonArray { 5 })));

            result.IsSuccess.Should().BeFalse();
            result.OutputItems.Should().ContainSingle().Which.IsError.Should().BeTrue();
        }

        [Fact] // H3
        public void Is_the_v2_only_manual_type()
        {
            var node = new TriggerManualV2Node();

            node.NodeType.Should().Be("manual");
            node.Version.Should().Be("v2");
            node.Versions.Should().Equal("v2");
        }
    }
}
