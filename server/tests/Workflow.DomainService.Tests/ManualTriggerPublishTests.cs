using Workflow.DomainService.Dtos;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using MongoDB.Bson;
using Scheduler.DomainService.Dtos.Requests;
using Scheduler.DomainService.Services;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// #164 H5, H16: publishing (new version or an existing version) and restoring store a Manual Trigger's
    /// parameters as <c>{}</c>, keep its pin data, succeed, and create no schedule for it.
    /// </summary>
    public sealed class ManualTriggerPublishTests : IDisposable
    {
        private readonly Mock<IWorkflowRepository> _workflowRepository = new();
        private readonly Mock<IWorkflowVersionRepository> _workflowVersionRepository = new();
        private readonly Mock<IScheduleService> _scheduleService = new();
        private readonly WorkflowService _service;

        public ManualTriggerPublishTests()
        {
            TestBlocksContext.Set("tenant-wf", "user-wf");
            _service = new WorkflowService(
                _workflowRepository.Object,
                _workflowVersionRepository.Object,
                _scheduleService.Object,
                Mock.Of<ILogger<WorkflowService>>(),
                Mock.Of<global::Workflow.DomainService.Actions.IActionsRepository>(),
                Mock.Of<FluentValidation.IValidator<WorkflowUpdateSettingsRequestDto>>());
        }

        public void Dispose() => TestBlocksContext.Clear();

        private static readonly BsonArray Pin = new() { new BsonDocument("a", 1) };

        /// <summary>
        /// A graph whose Manual Trigger still holds parameters (saved through the raw API before #164), next to a
        /// Webhook trigger (a workflow with only Manual Triggers may not be published). <paramref name="withWebhook"/>
        /// false leaves the Manual Trigger as its only trigger.
        /// </summary>
        private static WorkflowEntity Graph(bool withWebhook = true)
        {
            var graph = ManualGraph();
            if (withWebhook)
            {
                graph.Nodes.Add(new NodeEntity
                {
                    Id = "hook1", Name = "Webhook", Category = "trigger", Type = "webhook", Version = "v1",
                    Position = new Position(), Parameters = new BsonDocument(),
                });
            }
            return graph;
        }

        private static WorkflowEntity ManualGraph() => new()
        {
            ItemId = "wf-1",
            Name = "Workflow",
            TenantId = "tenant-wf",
            Nodes = new List<NodeEntity>
            {
                new()
                {
                    Id = "m1", Name = "Manual", Category = "trigger", Type = "manual", Version = "v2",
                    Position = new Position(), Parameters = new BsonDocument { { "authType", "none" }, { "x", 1 } },
                    PinData = new BsonArray(Pin),
                },
                new()
                {
                    Id = "code1", Name = "Code", Category = "action", Type = "code", Version = "v1",
                    Position = new Position(), Parameters = new BsonDocument("code", "return items;"),
                },
            },
            Edges = new(),
            Settings = new(),
        };

        private static void ShouldBeCleared(WorkflowEntity graph)
        {
            var manual = graph.Nodes.Single(n => n.Id == "m1");
            manual.Parameters.Should().BeEmpty();
            manual.PinData.Should().Equal(Pin.Values);
            graph.Nodes.Single(n => n.Id == "code1").Parameters["code"].AsString.Should().Be("return items;");
        }

        private void VerifyNoSchedule() =>
            _scheduleService.Verify(s => s.CreateWorkflowScheduleAsync(It.IsAny<CreateWorkflowScheduleRequest>()), Times.Never);

        [Fact] // H5, H16
        public async Task PublishNewVersion_StoresEmptyParametersInTheWorkflowAndTheVersion_AndCreatesNoSchedule()
        {
            var workflow = Graph();
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf-1")).ReturnsAsync(workflow);
            WorkflowVersionEntity? version = null;
            _workflowVersionRepository.Setup(r => r.CreateWorkflowVersionAsync(It.IsAny<WorkflowVersionEntity>()))
                .Callback<WorkflowVersionEntity>(v => version = v).Returns(Task.CompletedTask);

            var result = await _service.PublishNewVersionAsync("tenant-wf", new WorkflowPublishNewVersionRequestDto { WorkflowId = "wf-1", Name = "v1" });

            result.IsSuccess.Should().BeTrue();
            ShouldBeCleared(version!.Snapshot);
            ShouldBeCleared(workflow);
            workflow.IsPublished.Should().BeTrue();
            // T6: copied like every trigger; no reader matches the type, so nothing is registered for it.
            workflow.PublishedMeta!.TriggerNodes.Single(n => n.Id == "m1").Parameters.Should().BeEmpty();
            VerifyNoSchedule();
            _workflowRepository.Verify(r => r.UpdateWorkflowAsync(workflow), Times.Once);
        }

        [Fact] // H5, H16
        public async Task PublishVersion_StoresEmptyParametersInTheWorkflow_AndCreatesNoSchedule()
        {
            var workflow = Graph();
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf-1")).ReturnsAsync(workflow);
            _workflowVersionRepository.Setup(r => r.GetWorkflowVersionAsync("tenant-wf", "ver-1")).ReturnsAsync(new WorkflowVersionEntity
            {
                ItemId = "ver-1", WorkflowId = "wf-1", TenantId = "tenant-wf", Name = "v1", Snapshot = Graph(),
            });

            var result = await _service.PublishVersionAsync("tenant-wf", new WorkflowPublishVersionRequestDto { WorkflowId = "wf-1", VersionId = "ver-1" });

            result.IsSuccess.Should().BeTrue();
            ShouldBeCleared(workflow);
            workflow.PublishedVersionId.Should().Be("ver-1");
            VerifyNoSchedule();
        }

        [Fact]
        public async Task PublishNewVersion_WithOnlyManualTriggers_IsRefusedAndChangesNothing()
        {
            var workflow = Graph(withWebhook: false);
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf-1")).ReturnsAsync(workflow);

            var result = await _service.PublishNewVersionAsync("tenant-wf", new WorkflowPublishNewVersionRequestDto { WorkflowId = "wf-1", Name = "v1" });

            result.IsSuccess.Should().BeFalse();
            result.Errors!.Values.Should().Contain(WorkflowService.OnlyManualTriggersMessage);
            workflow.IsPublished.Should().BeFalse();
            _workflowVersionRepository.Verify(r => r.CreateWorkflowVersionAsync(It.IsAny<WorkflowVersionEntity>()), Times.Never);
            _workflowRepository.Verify(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()), Times.Never);
            VerifyNoSchedule();
        }

        [Fact]
        public async Task PublishVersion_WhoseSnapshotHasOnlyManualTriggers_IsRefusedAndChangesNothing()
        {
            var workflow = Graph();
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf-1")).ReturnsAsync(workflow);
            _workflowVersionRepository.Setup(r => r.GetWorkflowVersionAsync("tenant-wf", "ver-1")).ReturnsAsync(new WorkflowVersionEntity
            {
                ItemId = "ver-1", WorkflowId = "wf-1", TenantId = "tenant-wf", Name = "v1", Snapshot = Graph(withWebhook: false),
            });

            var result = await _service.PublishVersionAsync("tenant-wf", new WorkflowPublishVersionRequestDto { WorkflowId = "wf-1", VersionId = "ver-1" });

            result.IsSuccess.Should().BeFalse();
            result.Errors!.Values.Should().Contain(WorkflowService.OnlyManualTriggersMessage);
            workflow.IsPublished.Should().BeFalse();
            _workflowRepository.Verify(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()), Times.Never);
            VerifyNoSchedule();
        }

        [Fact] // H5
        public async Task Restore_StoresEmptyParametersInTheRestoredDraft()
        {
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf-1")).ReturnsAsync(Graph());
            _workflowVersionRepository.Setup(r => r.GetWorkflowVersionAsync("tenant-wf", "ver-1")).ReturnsAsync(new WorkflowVersionEntity
            {
                ItemId = "ver-1", WorkflowId = "wf-1", TenantId = "tenant-wf", Name = "v1", Snapshot = Graph(),
            });
            WorkflowEntity? saved = null;
            _workflowRepository.Setup(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()))
                .Callback<WorkflowEntity>(w => saved = w).Returns(Task.CompletedTask);

            var result = await _service.RestoreAsync("tenant-wf", new WorkflowRestoreRequestDto { WorkflowId = "wf-1", VersionId = "ver-1" });

            result.IsSuccess.Should().BeTrue();
            ShouldBeCleared(saved!);
        }
    }
}
