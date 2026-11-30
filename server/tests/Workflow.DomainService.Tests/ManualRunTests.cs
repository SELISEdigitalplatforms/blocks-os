using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using Moq;
using Workflow.DomainService.Dtos;
using Workflow.DomainService.Events;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using Workflow.DomainService.Utils;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// <c>Workflow/ManualRun</c> (#164 §6.3): queues one Test execution of the saved draft from the chosen Manual
    /// Trigger under the caller's identity, writes nothing to the stored workflow, and refuses everything else
    /// without an execution or a message.
    /// </summary>
    public sealed class ManualRunTests : IDisposable
    {
        private const string Tenant = "tenant-1";
        private const string Caller = "user-1";

        private readonly Mock<IWorkflowRepository> _workflows = new();
        private readonly Mock<IWorkflowExecutionRepository> _executions = new();
        private readonly Mock<IWorkflowVersionRepository> _versions = new(MockBehavior.Strict);
        private readonly Mock<IWorkflowEngineService> _engine = new(MockBehavior.Strict);
        private readonly Mock<IWorkflowNotificationService> _notifications = new();
        private readonly Mock<IMessageClient> _messages = new();
        private readonly RecordingLogger<WorkflowExecutionService> _log = new();
        private readonly RecordingLogger<WorkflowExecutionLogger> _executionLog = new();
        private readonly WorkflowExecutionService _sut;

        private readonly List<WorkflowExecutionEntity> _created = new();
        private readonly List<ConsumerMessage<AddExcuationNodeEvent>> _sent = new();
        private readonly List<string?> _userAtSend = new();

        public ManualRunTests()
        {
            TestBlocksContext.Set(Tenant, Caller);
            _executions.Setup(r => r.CreateAsync(It.IsAny<WorkflowExecutionEntity>()))
                .Callback((WorkflowExecutionEntity e) => { lock (_created) _created.Add(e); })
                .ReturnsAsync((WorkflowExecutionEntity e) => e);
            _executions.Setup(r => r.UpdateAsync(It.IsAny<WorkflowExecutionEntity>())).Returns(Task.CompletedTask);
            _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<AddExcuationNodeEvent>>()))
                .Callback((ConsumerMessage<AddExcuationNodeEvent> m) =>
                {
                    lock (_sent)
                    {
                        _sent.Add(m);
                        _userAtSend.Add(BlocksContext.GetContext().UserId);
                    }
                })
                .Returns(Task.CompletedTask);

            _sut = new WorkflowExecutionService(
                new WorkflowExecutionStores(_workflows.Object, _executions.Object, _versions.Object),
                _messages.Object,
                _log,
                _engine.Object,
                _notifications.Object,
                new WorkflowExecutionLogger(_executionLog),
                new WorkflowTriggerAccess(Mock.Of<IWorkflowAuthService>(), Mock.Of<IDelegationGrantFactory>(), Mock.Of<IInProcessGrantReleaser>(), Mock.Of<IWebhookIntake>()));
        }

        public void Dispose() => TestBlocksContext.Clear();

        // ---- fixtures ----

        private static readonly BsonArray TwoItems = new() { new BsonDocument("a", 1), new BsonDocument("a", 2) };

        private static NodeEntity Manual(string id, BsonArray? pinData = null, BsonDocument? parameters = null) => new()
        {
            Id = id, Name = $"Manual {id}", Category = LogicConstants.TriggerCategory, Type = LogicConstants.ManualTriggerNodeType,
            Version = "v2", Position = new Position(), Parameters = parameters ?? new BsonDocument(), PinData = pinData,
        };

        private static NodeEntity Webhook() => new()
        {
            Id = "hook1", Name = "Webhook", Category = LogicConstants.TriggerCategory, Type = "webhook", Version = "v1",
            Position = new Position(), Parameters = new BsonDocument("authType", "none"),
        };

        private static NodeEntity Code() => new()
        {
            Id = "code1", Name = "Code", Category = "action", Type = "code", Version = "v1",
            Position = new Position(), Parameters = new BsonDocument("code", "return items;"),
        };

        private static WorkflowEntity Draft(params NodeEntity[] nodes) => new()
        {
            TenantId = Tenant, ItemId = "wf1", Name = "Orders", Nodes = nodes.ToList(), Edges = [],
        };

        private WorkflowEntity Stored(WorkflowEntity draft)
        {
            _workflows.Setup(r => r.GetWorkflowAsync(Tenant, "wf1")).ReturnsAsync(draft);
            return draft;
        }

        private Task<BaseMutationResponse> Run(string nodeId, string workflowId = "wf1") =>
            _sut.ManualRunAsync(Tenant, new ManualRunRequestDto { WorkflowId = workflowId, NodeId = nodeId });

        private void VerifyNothingStarted()
        {
            _executions.Verify(r => r.CreateAsync(It.IsAny<WorkflowExecutionEntity>()), Times.Never);
            _executions.Verify(r => r.UpdateAsync(It.IsAny<WorkflowExecutionEntity>()), Times.Never);
            _messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<AddExcuationNodeEvent>>()), Times.Never);
            _workflows.Verify(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()), Times.Never);
        }

        private static void ShouldBeRefused(BaseMutationResponse response, string message)
        {
            response.IsSuccess.Should().BeFalse();
            response.ItemId.Should().BeNull();
            response.Errors.Should().BeEquivalentTo(new Dictionary<string, string> { ["Message"] = message });
        }

        // ---- started ----

        [Fact] // H7, H8, H9, H10 (unpinned), example 1, performance contract 1
        public async Task Started_queues_one_test_execution_from_the_manual_node()
        {
            Stored(Draft(Manual("m1"), Code()));

            var response = await Run("m1");

            response.IsSuccess.Should().BeTrue();
            response.Errors.Should().BeNull();
            var execution = _created.Should().ContainSingle().Subject;
            response.ItemId.Should().Be(execution.Id).And.MatchRegex("^[0-9a-f]{32}$");
            execution.ExecutionMode.Should().Be(WorkflowExecutionMode.Test);
            execution.Status.Should().Be(WorkflowExecutionStatus.Queued);
            execution.ActiveNodeIds.Should().Equal("m1");
            execution.TriggerMetadata.TriggerNodeId.Should().Be("m1");
            execution.TriggerMetadata.TriggerType.Should().Be("manual");
            execution.TriggerMetadata.TriggerData.Should().BeEmpty();
            execution.Context[LogicConstants.ExecutionInputKey].AsBsonArray.Should().BeEmpty();

            var testMeta = execution.WorkflowSnapshot.TestMeta!;
            testMeta.UserIds.Should().Equal(Caller);
            testMeta.IsListening.Should().BeFalse();
            testMeta.ListenerTriggerNodes.Should().BeEmpty();
            testMeta.CompletionNodeId.Should().BeNull();

            var message = _sent.Should().ContainSingle().Subject;
            message.ConsumerName.Should().Be(LogicConstants.NodeQueueFor(execution.Id!));
            message.Payload.Should().BeEquivalentTo(new AddExcuationNodeEvent
            {
                TenantId = Tenant, WorkflowId = "wf1", WorkflowExecutionId = execution.Id!, NodeId = "m1",
            });
            _userAtSend.Should().Equal(Caller);

            _workflows.Verify(r => r.GetWorkflowAsync(Tenant, "wf1"), Times.Once);
            _executions.Verify(r => r.CreateAsync(It.IsAny<WorkflowExecutionEntity>()), Times.Once);
            _executions.Verify(r => r.UpdateAsync(execution), Times.Once);
            _notifications.Verify(n => n.NotifyExecutionEventAsync(execution, null, "WorkflowStarted",
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
            _messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<AddExcuationNodeEvent>>()), Times.Once);
            _workflows.Verify(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()), Times.Never);
            _engine.VerifyNoOtherCalls();
            _log.Entries.Should().Contain(e => e.Level == LogLevel.Information
                && e.Message == $"Queued manual execution {execution.Id} for WorkflowId: wf1");
        }

        [Fact] // H10, example 2
        public async Task Pinned_manual_node_starts_with_a_copy_of_its_pin_data()
        {
            var draft = Stored(Draft(Manual("m1", (BsonArray)TwoItems.DeepClone()), Code()));

            (await Run("m1")).IsSuccess.Should().BeTrue();

            var execution = _created.Single();
            execution.TriggerMetadata.TriggerData.Should().Equal(TwoItems.Values);
            execution.Context[LogicConstants.ExecutionInputKey].AsBsonArray.Should().Equal(TwoItems.Values);
            execution.TriggerMetadata.TriggerData.Should().NotBeSameAs(draft.Nodes[0].PinData);
            execution.TriggerMetadata.TriggerData[0].Should().NotBeSameAs(draft.Nodes[0].PinData![0]);
            draft.Nodes[0].PinData.Should().Equal(TwoItems.Values);
        }

        [Fact] // H11
        public async Task With_several_manual_triggers_the_named_one_starts_the_run()
        {
            Stored(Draft(Manual("m1"), Manual("m2", new BsonArray { new BsonDocument("b", 1) }), Code()));

            (await Run("m2")).IsSuccess.Should().BeTrue();

            var execution = _created.Single();
            execution.TriggerMetadata.TriggerNodeId.Should().Be("m2");
            execution.ActiveNodeIds.Should().Equal("m2");
            execution.TriggerMetadata.TriggerData.Should().Equal((new BsonArray { new BsonDocument("b", 1) }).Values);
            _sent.Single().Payload.NodeId.Should().Be("m2");
        }

        [Fact] // C4, C16
        public async Task The_stored_workflow_and_its_listening_TestMeta_are_never_written()
        {
            var listening = new TestWorkflowMeta { IsListening = true, ListenerTriggerNodes = [Webhook()], UserIds = ["someone-else"], CompletionNodeId = "code1" };
            // The repository hands out a fresh copy per read, as Mongo does; `stored` stands for the document.
            var stored = Draft(Manual("m1"), Webhook(), Code());
            stored.TestMeta = listening;
            _workflows.Setup(r => r.GetWorkflowAsync(Tenant, "wf1")).ReturnsAsync(() =>
            {
                var copy = Draft(Manual("m1"), Webhook(), Code());
                copy.TestMeta = new TestWorkflowMeta { IsListening = true, ListenerTriggerNodes = [Webhook()], UserIds = ["someone-else"], CompletionNodeId = "code1" };
                return copy;
            });

            (await Run("m1")).IsSuccess.Should().BeTrue();

            _workflows.Verify(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()), Times.Never);
            stored.TestMeta.Should().BeSameAs(listening);
            listening.IsListening.Should().BeTrue();
            listening.UserIds.Should().Equal("someone-else");
            // The run's own TestMeta reaches only the caller and stops at no node.
            _created.Single().WorkflowSnapshot.TestMeta!.UserIds.Should().Equal(Caller);
            _created.Single().WorkflowSnapshot.TestMeta!.CompletionNodeId.Should().BeNull();
        }

        [Fact] // C5
        public async Task A_published_workflow_runs_its_draft_and_the_version_store_is_never_read()
        {
            var draft = Draft(Manual("m1"), Code());
            draft.IsPublished = true;
            draft.PublishedVersionId = "ver-1";
            Stored(draft);

            (await Run("m1")).IsSuccess.Should().BeTrue();

            _created.Single().WorkflowSnapshot.Should().BeSameAs(draft);
            _created.Single().WorkflowSnapshot.Nodes.Select(n => n.Id).Should().Equal("m1", "code1");
            _versions.VerifyNoOtherCalls();
        }

        [Fact] // C15
        public async Task A_stored_manual_node_with_parameters_is_snapshotted_with_empty_parameters()
        {
            Stored(Draft(Manual("m1", parameters: new BsonDocument { { "authType", "none" }, { "x", 1 } }), Code()));

            (await Run("m1")).IsSuccess.Should().BeTrue();

            var snapshot = _created.Single().WorkflowSnapshot;
            snapshot.Nodes[0].Parameters.Should().BeEmpty();
            snapshot.Nodes[1].Parameters["code"].AsString.Should().Be("return items;");
        }

        [Fact] // C10
        public async Task Two_concurrent_starts_create_two_executions_and_queue_both()
        {
            Stored(Draft(Manual("m1"), Code()));
            _workflows.Setup(r => r.GetWorkflowAsync(Tenant, "wf1")).ReturnsAsync(() => Draft(Manual("m1"), Code()));

            var responses = await Task.WhenAll(Run("m1"), Run("m1"));

            responses.Should().OnlyContain(r => r.IsSuccess);
            responses.Select(r => r.ItemId).Distinct().Should().HaveCount(2);
            _created.Should().HaveCount(2);
            _sent.Select(m => m.Payload.WorkflowExecutionId).Should().BeEquivalentTo(responses.Select(r => r.ItemId));
        }

        // ---- refused ----

        [Fact] // C1
        public async Task Unknown_workflow_is_refused_and_starts_nothing()
        {
            _workflows.Setup(r => r.GetWorkflowAsync(Tenant, "other")).ReturnsAsync((WorkflowEntity?)null);

            ShouldBeRefused(await Run("m1", workflowId: "other"), "Workflow not found");
            VerifyNothingStarted();
        }

        [Fact] // C1: an empty id is "not found", without a lookup
        public async Task Empty_workflow_id_is_not_found()
        {
            ShouldBeRefused(await Run("m1", workflowId: ""), "Workflow not found");
            _workflows.Verify(r => r.GetWorkflowAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            VerifyNothingStarted();
        }

        [Theory] // C2
        [InlineData("missing")]
        [InlineData("")]
        public async Task A_node_not_in_the_draft_is_refused_and_starts_nothing(string nodeId)
        {
            Stored(Draft(Manual("m1"), Code()));

            ShouldBeRefused(await Run(nodeId), "Trigger node not found");
            VerifyNothingStarted();
        }

        public static TheoryData<string> NotManualTriggers => new() { "hook1", "code1", "manualAction" };

        [Theory] // C2, example 3
        [MemberData(nameof(NotManualTriggers))]
        public async Task A_node_that_is_not_a_manual_trigger_is_refused_and_starts_nothing(string nodeId)
        {
            var manualTypedAction = Manual("manualAction");
            manualTypedAction.Category = "action";
            Stored(Draft(Manual("m1"), Webhook(), Code(), manualTypedAction));

            ShouldBeRefused(await Run(nodeId), "The node is not a Manual Trigger");
            VerifyNothingStarted();
        }

        // ---- start failures ----

        [Fact] // C9
        public async Task A_queue_failure_answers_the_generic_refusal_and_logs_only_the_id_and_exception_type()
        {
            Stored(Draft(Manual("m1", new BsonArray { new BsonDocument("secretPin", "pin-value-1") },
                new BsonDocument("token", "param-value-1")), Code()));
            _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<AddExcuationNodeEvent>>()))
                .ThrowsAsync(new TimeoutException("broker said param-value-1"));

            ShouldBeRefused(await Run("m1"), "The workflow run could not be started");

            // T4: the execution already written stays as it is.
            _created.Should().ContainSingle();
            var error = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Subject;
            error.Message.Should().Be("Failed to start manual execution for WorkflowId: wf1 (TimeoutException)");
            error.Exception.Should().BeNull();
            _executionLog.Entries.Should().Contain(e => e.Message.Contains("TimeoutException"));
            foreach (var entry in _log.Entries.Select(e => e.Message).Concat(_executionLog.Entries.Select(e => e.Message)))
            {
                entry.Should().NotContain("param-value-1").And.NotContain("pin-value-1").And.NotContain("secretPin");
            }
        }

        [Fact] // C9
        public async Task A_create_failure_answers_the_generic_refusal_and_queues_nothing()
        {
            Stored(Draft(Manual("m1"), Code()));
            _executions.Setup(r => r.CreateAsync(It.IsAny<WorkflowExecutionEntity>())).ThrowsAsync(new InvalidOperationException("db down"));

            ShouldBeRefused(await Run("m1"), "The workflow run could not be started");
            _messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<AddExcuationNodeEvent>>()), Times.Never);
            _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error
                && e.Message == "Failed to start manual execution for WorkflowId: wf1 (InvalidOperationException)");
        }
    }

    /// <summary>Records formatted log lines, so tests can check what reached the log and what did not.</summary>
    internal sealed class RecordingLogger<T> : ILogger<T>
    {
        public sealed record Entry(LogLevel Level, string Message, Exception? Exception);

        private readonly List<Entry> _entries = new();

        public IReadOnlyList<Entry> Entries
        {
            get { lock (_entries) return _entries.ToList(); }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_entries) _entries.Add(new Entry(logLevel, formatter(state, exception), exception));
        }
    }
}
