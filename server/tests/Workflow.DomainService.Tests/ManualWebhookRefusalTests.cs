using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using Blocks.Genesis;
using Workflow.DomainService.Events;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using Workflow.DomainService.Utils;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// #164 C6, C7, example 4: a Manual Trigger's id is refused by the webhook endpoints. Its stored parameters are
    /// always <c>{}</c>, so the production webhook finds no <c>authType</c> and fails closed (401) before reading the
    /// body; the test webhook answers "not listening" because TriggerListener never enables a Manual Trigger.
    /// </summary>
    public sealed class ManualWebhookRefusalTests : IDisposable
    {
        private readonly Mock<IWorkflowRepository> _workflows = new();
        private readonly Mock<IWorkflowExecutionRepository> _executions = new();
        private readonly Mock<IWorkflowVersionRepository> _versions = new();
        private readonly Mock<IWorkflowAuthService> _auth = new();
        private readonly Mock<IWebhookIntake> _intake = new(MockBehavior.Strict);
        private readonly Mock<IMessageClient> _messages = new();
        private readonly WorkflowExecutionService _sut;

        public ManualWebhookRefusalTests()
        {
            TestBlocksContext.Set("tenant-1");
            _sut = new WorkflowExecutionService(
                new WorkflowExecutionStores(_workflows.Object, _executions.Object, _versions.Object),
                _messages.Object,
                NullLogger<WorkflowExecutionService>.Instance,
                Mock.Of<IWorkflowEngineService>(),
                Mock.Of<IWorkflowNotificationService>(),
                new WorkflowExecutionLogger(NullLogger<WorkflowExecutionLogger>.Instance),
                new WorkflowTriggerAccess(_auth.Object, Mock.Of<IDelegationGrantFactory>(), Mock.Of<IInProcessGrantReleaser>(), _intake.Object));
        }

        public void Dispose() => TestBlocksContext.Clear();

        /// <summary>A graph saved with an <c>authType</c> on its Manual Trigger, then cleaned as every save is.</summary>
        private static WorkflowEntity SavedGraph()
        {
            var graph = new WorkflowEntity
            {
                TenantId = "tenant-1",
                ItemId = "wf1",
                Nodes =
                [
                    new NodeEntity
                    {
                        Id = "m1", Name = "Manual", Category = "trigger", Type = "manual", Version = "v2", Position = new Position(),
                        Parameters = new BsonDocument { { "authType", "none" }, { "x", 1 } },
                    },
                    new NodeEntity
                    {
                        Id = "code1", Name = "Code", Category = "action", Type = "code", Version = "v1", Position = new Position(),
                        Parameters = new BsonDocument(),
                    },
                ],
                Edges = [new EdgeEnity { Id = "e1", Source = "m1", Target = "code1", SourceHandle = "source", TargetHandle = "target" }],
            };
            WorkflowProcessor.Sanitize(graph);
            return graph;
        }

        private void VerifyNothingCreated()
        {
            _executions.Verify(r => r.CreateAsync(It.IsAny<WorkflowExecutionEntity>()), Times.Never);
            _messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<AddExcuationNodeEvent>>()), Times.Never);
        }

        [Fact] // C6, example 4
        public async Task The_production_webhook_refuses_a_published_manual_node_with_401_before_reading_the_body()
        {
            SavedGraph().Nodes[0].Parameters.Should().BeEmpty();
            _workflows.Setup(r => r.GetWorkflowAsync("tenant-1", "wf1")).ReturnsAsync(new WorkflowEntity
            {
                TenantId = "tenant-1", ItemId = "wf1", IsPublished = true, PublishedVersionId = "ver-1",
            });
            _versions.Setup(r => r.GetWorkflowVersionAsync("tenant-1", "ver-1")).ReturnsAsync(new WorkflowVersionEntity
            {
                TenantId = "tenant-1", ItemId = "ver-1", WorkflowId = "wf1", Name = "v1", Snapshot = SavedGraph(),
            });

            var act = () => _sut.TriggerWebhookAsync("wf1", "m1", "tenant-1", WebhookRequests.Json("{\"a\":1}"));

            await act.Should().ThrowAsync<UnauthorizedAccessException>();
            VerifyNothingCreated();
            _intake.VerifyNoOtherCalls();
            _auth.VerifyNoOtherCalls();
        }

        [Fact] // C7
        public async Task The_test_webhook_answers_not_listening_for_a_manual_node()
        {
            var draft = SavedGraph();
            draft.TestMeta = null;
            _workflows.Setup(r => r.GetWorkflowAsync("tenant-1", "wf1")).ReturnsAsync(draft);

            var result = await _sut.TriggerTestWebhookAsync("wf1", "m1", "tenant-1", WebhookRequests.Json("{}"));

            result.ExecutionId.Should().BeNull();
            result.Status.Should().Be("The requested webhook m1 is not listening for test executions. Please activate the test mode in the workflow");
            VerifyNothingCreated();
            _intake.VerifyNoOtherCalls();
        }
    }
}
