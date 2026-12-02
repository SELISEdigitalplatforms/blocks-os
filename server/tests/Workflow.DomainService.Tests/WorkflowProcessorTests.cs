using System.Text.Json;
using Workflow.DomainService.Dtos;
using Workflow.DomainService.Entities;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using Workflow.DomainService.Utils;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using MongoDB.Bson;
using Scheduler.DomainService.Services;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// WorkflowProcessor runs before every save and every response. Its rule today: older editors saved
    /// clientSecret and clientCredential_composite on Client Credential nodes; they are removed and the client
    /// id is kept.
    /// </summary>
    public sealed class WorkflowProcessorTests : IDisposable
    {
        private const string LegacyParameters =
            "{\"authenticationType\":\"clientCredential\",\"clientId\":\"c1\",\"clientSecret\":\"s3cr3t\",\"clientCredential_composite\":\"c1:::s3cr3t\",\"url\":\"https://api.test\"}";

        private readonly Mock<IWorkflowRepository> _workflowRepository = new();
        private readonly Mock<IWorkflowVersionRepository> _workflowVersionRepository = new();
        private readonly WorkflowService _workflowService;
        private readonly WorkflowVersionService _versionService;

        public WorkflowProcessorTests()
        {
            TestBlocksContext.Set("tenant-wf", "user-wf");
            _workflowService = new WorkflowService(
                _workflowRepository.Object,
                _workflowVersionRepository.Object,
                Mock.Of<IScheduleService>(),
                Mock.Of<ILogger<WorkflowService>>(),
                Mock.Of<global::Workflow.DomainService.Actions.IActionsRepository>(),
                Mock.Of<FluentValidation.IValidator<WorkflowUpdateSettingsRequestDto>>());
            _versionService = new WorkflowVersionService(
                _workflowVersionRepository.Object,
                _workflowRepository.Object,
                Mock.Of<ILogger<WorkflowVersionService>>());
        }

        public void Dispose() => TestBlocksContext.Clear();

        private static NodeEntity NodeEntity(string parameters) => new()
        {
            Id = "n1",
            Name = "HTTP Request",
            Category = "action",
            Type = "httpRequest",
            Version = "1",
            Position = new Position { X = 1, Y = 2 },
            Parameters = BsonDocument.Parse(parameters),
            Settings = new BsonDocument(),
        };

        private static WorkflowEntity Workflow(string parameters = LegacyParameters) => new()
        {
            ItemId = "wf1",
            TenantId = "tenant-wf",
            Name = "wf",
            Nodes = new List<NodeEntity> { NodeEntity(parameters) },
            Edges = new List<EdgeEnity>(),
        };

        private static void ShouldHaveNoLegacyKeys(BsonDocument parameters)
        {
            parameters.Names.Should().NotContain(n => n.Equals("clientSecret", StringComparison.OrdinalIgnoreCase));
            parameters.Names.Should().NotContain(n => n.Equals("clientCredential_composite", StringComparison.OrdinalIgnoreCase));
        }

        // ---------- the rule: legacy client-credential keys ----------

        private static BsonDocument Prepared(string parameters)
        {
            var nodes = new List<NodeEntity> { NodeEntity(parameters) };
            WorkflowProcessor.Sanitize(nodes);
            return nodes[0].Parameters;
        }

        [Fact]
        public void Sanitize_RemovesBothKeys_KeepsEverythingElse()
        {
            var parameters = Prepared(LegacyParameters);

            ShouldHaveNoLegacyKeys(parameters);
            parameters["clientId"].AsString.Should().Be("c1");
            parameters["authenticationType"].AsString.Should().Be("clientCredential");
            parameters["url"].AsString.Should().Be("https://api.test");
        }

        [Fact]
        public void Sanitize_IgnoresLetterCase()
        {
            var parameters = Prepared("{\"clientId\":\"c1\",\"ClientSecret\":\"s\",\"CLIENTCREDENTIAL_COMPOSITE\":\"c1:::s\"}");

            ShouldHaveNoLegacyKeys(parameters);
            parameters["clientId"].AsString.Should().Be("c1");
        }

        [Theory]
        [InlineData("{\"clientCredential_composite\":\"c9:::secret\"}")]
        [InlineData("{\"clientId\":\"\",\"clientCredential_composite\":\" c9 :::secret\"}")]
        [InlineData("{\"clientId\":null,\"clientCredential_composite\":\"c9\"}")]
        public void Sanitize_TakesClientIdFromComposite_WhenMissing(string json)
        {
            var parameters = Prepared(json);

            ShouldHaveNoLegacyKeys(parameters);
            parameters["clientId"].AsString.Should().Be("c9");
        }

        [Fact]
        public void Sanitize_KeepsExistingClientId_OverComposite()
        {
            Prepared("{\"clientId\":\"c1\",\"clientCredential_composite\":\"other:::s\"}")["clientId"].AsString.Should().Be("c1");
        }

        [Fact]
        public void Sanitize_WithoutLegacyKeys_LeavesParametersAsTheyAre()
        {
            const string json = "{\"url\":\"https://api.test\",\"nested\":{\"clientSecret\":\"kept\"}}";

            var parameters = Prepared(json);

            parameters.Equals(BsonDocument.Parse(json)).Should().BeTrue("only top-level keys are legacy node parameters");
        }

        [Fact]
        public void Sanitize_NullInputs_DoNotThrow()
        {
            FluentActions.Invoking(() =>
            {
                WorkflowProcessor.Sanitize((WorkflowEntity?)null);
                WorkflowProcessor.Sanitize((WorkflowVersionEntity?)null);
                WorkflowProcessor.Sanitize((WorkflowExecutionEntity?)null);
                WorkflowProcessor.Sanitize((IEnumerable<NodeEntity>?)null);
                WorkflowProcessor.Sanitize(new WorkflowVersionEntity { ItemId = "v", WorkflowId = "wf1", TenantId = "tenant-wf", Name = "v", Snapshot = null! });
                WorkflowProcessor.Sanitize(new List<NodeEntity> { new() { Id = "n", Name = "n", Category = "action", Type = "httpRequest", Version = "1", Position = new Position(), Parameters = null! } });
            }).Should().NotThrow();
        }

        [Fact]
        public void Sanitize_Version_CleansSnapshot()
        {
            var version = new WorkflowVersionEntity { ItemId = "v1", WorkflowId = "wf1", TenantId = "tenant-wf", Name = "v", Snapshot = Workflow() };

            WorkflowProcessor.Sanitize(version);

            ShouldHaveNoLegacyKeys(version.Snapshot.Nodes[0].Parameters);
        }

        [Fact]
        public void Sanitize_Execution_CleansSnapshot()
        {
            var execution = new WorkflowExecutionEntity { Id = "e1", WorkflowId = "wf1", WorkflowName = "wf", TenantId = "tenant-wf", TriggerMetadata = new TriggerMetadata(), WorkflowSnapshot = Workflow() };

            WorkflowProcessor.Sanitize(execution);

            ShouldHaveNoLegacyKeys(execution.WorkflowSnapshot.Nodes[0].Parameters);
        }

        [Fact]
        public void Sanitize_Items_RemovesPascalCaseClientSecretFromItemParameters()
        {
            var items = new List<WorkflowItemExecutionEntity>
            {
                new()
                {
                    Id = "i1",
                    WorkflowExecutionId = "e1",
                    TenantId = "tenant-wf",
                    NodeId = "n1",
                    NodeExecutionId = "ne1",
                    NodeName = "Data Action",
                    Branch = "main",
                    Data = new NodeOutputItemData
                    {
                        Parameters = BsonDocument.Parse("{\"AuthenticationType\":\"clientCredential\",\"ClientId\":\"c1\",\"ClientSecret\":\"s3cr3t\"}"),
                        Input = new BsonDocument(),
                        Output = new BsonDocument("ok", true),
                    },
                },
            };

            WorkflowProcessor.Sanitize(items);

            var parameters = items[0].Data.Parameters.AsBsonDocument;
            parameters.Contains("ClientSecret").Should().BeFalse();
            parameters["ClientId"].AsString.Should().Be("c1");
            parameters.Contains("clientId").Should().BeFalse("an existing ClientId in any case is kept as is");
            items[0].Data.Output["ok"].AsBoolean.Should().BeTrue();
        }

        // ---------- saves ----------

        [Fact]
        public async Task Create_SavesWithoutLegacyKeys()
        {
            WorkflowEntity? saved = null;
            _workflowRepository.Setup(r => r.CreateWorkflowAsync(It.IsAny<WorkflowEntity>()))
                .Callback<WorkflowEntity>(w => saved = w).Returns(Task.CompletedTask);

            await _workflowService.CreateAsync("tenant-wf", new WorkflowCreateRequestDto
            {
                Name = "wf",
                Nodes = new List<NodeDto> { new() { Id = "n1", Name = "n", Category = "action", Type = "httpRequest", Version = "1", Position = new Position(), Parameters = JsonDocument.Parse(LegacyParameters).RootElement.Clone() } },
            });

            ShouldHaveNoLegacyKeys(saved!.Nodes[0].Parameters);
            saved.Nodes[0].Parameters["clientId"].AsString.Should().Be("c1");
        }

        [Fact]
        public async Task Update_SavesWithoutLegacyKeys()
        {
            WorkflowEntity? saved = null;
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf1")).ReturnsAsync(Workflow("{}"));
            _workflowRepository.Setup(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()))
                .Callback<WorkflowEntity>(w => saved = w).Returns(Task.CompletedTask);

            await _workflowService.UpdateAsync("tenant-wf", new WorkflowUpdateRequestDto
            {
                ItemId = "wf1",
                Nodes = new List<NodeDto> { new() { Id = "n1", Name = "n", Category = "action", Type = "httpRequest", Version = "1", Position = new Position(), Parameters = JsonDocument.Parse(LegacyParameters).RootElement.Clone() } },
            });

            ShouldHaveNoLegacyKeys(saved!.Nodes[0].Parameters);
        }

        [Fact]
        public async Task Update_WithoutNodes_CleansTheStoredNodes()
        {
            WorkflowEntity? saved = null;
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf1")).ReturnsAsync(Workflow());
            _workflowRepository.Setup(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()))
                .Callback<WorkflowEntity>(w => saved = w).Returns(Task.CompletedTask);

            await _workflowService.UpdateAsync("tenant-wf", new WorkflowUpdateRequestDto { ItemId = "wf1", Name = "renamed" });

            ShouldHaveNoLegacyKeys(saved!.Nodes[0].Parameters);
        }

        [Fact]
        public async Task CreateVersion_SavesSnapshotWithoutLegacyKeys()
        {
            WorkflowVersionEntity? saved = null;
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf1")).ReturnsAsync(Workflow());
            _workflowVersionRepository.Setup(r => r.CreateWorkflowVersionAsync(It.IsAny<WorkflowVersionEntity>()))
                .Callback<WorkflowVersionEntity>(v => saved = v).Returns(Task.CompletedTask);

            await _versionService.CreateVersionAsync("tenant-wf", new WorkflowVersionCreateRequestDto { WorkflowId = "wf1", Name = "v" });

            ShouldHaveNoLegacyKeys(saved!.Snapshot.Nodes[0].Parameters);
        }

        [Fact]
        public async Task UpdateVersion_SavesSnapshotWithoutLegacyKeys()
        {
            WorkflowVersionEntity? saved = null;
            _workflowVersionRepository.Setup(r => r.GetWorkflowVersionAsync("tenant-wf", "v1"))
                .ReturnsAsync(new WorkflowVersionEntity { ItemId = "v1", WorkflowId = "wf1", TenantId = "tenant-wf", Name = "v", Snapshot = Workflow() });
            _workflowVersionRepository.Setup(r => r.UpdateWorkflowVersionAsync("tenant-wf", "v1", It.IsAny<WorkflowVersionEntity>()))
                .Callback<string, string, WorkflowVersionEntity>((_, _, v) => saved = v).ReturnsAsync((string _, string _, WorkflowVersionEntity v) => v);

            await _versionService.UpdateVersionAsync("tenant-wf", new WorkflowVersionUpdateRequestDto { VersionId = "v1", Name = "renamed" });

            ShouldHaveNoLegacyKeys(saved!.Snapshot.Nodes[0].Parameters);
        }

        // ---------- reads ----------

        [Fact]
        public async Task Get_ReturnsNodesWithoutLegacyKeys_AndWritesNothing()
        {
            var stored = Workflow();
            _workflowRepository.Setup(r => r.GetWorkflowForViewAsync("tenant-wf", "wf1")).ReturnsAsync(stored);

            var result = await _workflowService.GetAsync("tenant-wf", new WorkflowGetRequestDto { WorkflowId = "wf1" });

            var json = result.data!.Nodes[0].Parameters.GetRawText();
            json.Should().NotContain("s3cr3t");
            result.data.Nodes[0].Parameters.GetProperty("clientId").GetString().Should().Be("c1");
            _workflowRepository.Verify(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()), Times.Never);
        }

        [Fact]
        public async Task GetWorkflowByVersion_ReturnsNodesWithoutLegacyKeys()
        {
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf1")).ReturnsAsync(Workflow());
            _workflowVersionRepository.Setup(r => r.GetWorkflowVersionForViewAsync("tenant-wf", "v1"))
                .ReturnsAsync(new WorkflowVersionEntity { ItemId = "v1", WorkflowId = "wf1", TenantId = "tenant-wf", Name = "v", Snapshot = Workflow() });

            var result = await _workflowService.GetWorkflowByVersionAsync("tenant-wf", new GetWorkflowByVersionRequestDto { WorkflowId = "wf1", VersionId = "v1" });

            result.data!.Nodes[0].Parameters.GetRawText().Should().NotContain("s3cr3t");
        }

        // ---------- the rule: a Manual Trigger never keeps parameters (#164 §6.2) ----------

        private static NodeEntity ManualNode(BsonDocument? parameters, BsonArray? pinData = null, string category = "trigger") => new()
        {
            Id = "m1",
            Name = "Manual Trigger",
            Category = category,
            Type = "manual",
            Version = "v2",
            Position = new Position { X = 3, Y = 4 },
            Parameters = parameters!,
            Settings = new BsonDocument("notes", "kept"),
            PinData = pinData,
        };

        private static WorkflowEntity ManualWorkflow(NodeEntity manual) => new()
        {
            ItemId = "wf1",
            TenantId = "tenant-wf",
            Name = "wf",
            Nodes = new List<NodeEntity> { manual, NodeEntity("{\"authType\":\"none\",\"url\":\"https://api.test\"}") },
            Edges = new List<EdgeEnity>(),
        };

        [Fact] // H4, C14
        public void Sanitize_ManualNode_ClearsItsParameters()
        {
            var nodes = new List<NodeEntity> { ManualNode(BsonDocument.Parse("{\"authType\":\"none\",\"x\":1}")) };

            WorkflowProcessor.Sanitize(nodes);

            nodes[0].Parameters.Should().BeEmpty();
        }

        [Fact] // H4
        public void Sanitize_ManualNode_WithNullParameters_GetsAnEmptyDocument()
        {
            var nodes = new List<NodeEntity> { ManualNode(null) };

            WorkflowProcessor.Sanitize(nodes);

            nodes[0].Parameters.Should().BeEmpty();
        }

        [Fact] // H4, C14
        public void Sanitize_ManualNode_KeepsPinDataSettingsAndIdentity()
        {
            var pinned = ManualNode(BsonDocument.Parse("{\"x\":1}"), new BsonArray { new BsonDocument("a", 1) });
            var unpinned = ManualNode(BsonDocument.Parse("{\"x\":1}"));

            WorkflowProcessor.Sanitize(new List<NodeEntity> { pinned, unpinned });

            pinned.PinData.Should().Equal((new BsonArray { new BsonDocument("a", 1) }).Values);
            unpinned.PinData.Should().BeNull();
            pinned.Settings.Equals(new BsonDocument("notes", "kept")).Should().BeTrue();
            pinned.Id.Should().Be("m1");
            pinned.Name.Should().Be("Manual Trigger");
            pinned.Position.X.Should().Be(3);
        }

        [Fact] // T3
        public void Sanitize_ManualType_UnderAnotherCategory_IsAlsoCleared()
        {
            var nodes = new List<NodeEntity> { ManualNode(BsonDocument.Parse("{\"authType\":\"none\"}"), category: "action") };

            WorkflowProcessor.Sanitize(nodes);

            nodes[0].Parameters.Should().BeEmpty();
        }

        [Fact] // C14
        public void Sanitize_WebhookNode_KeepsItsParameters()
        {
            const string json = "{\"authType\":\"none\",\"httpResponseMode\":\"immediate\"}";
            var webhook = new NodeEntity
            {
                Id = "hook", Name = "Webhook", Category = "trigger", Type = "webhook", Version = "v1",
                Position = new Position(), Parameters = BsonDocument.Parse(json),
            };

            WorkflowProcessor.Sanitize(new List<NodeEntity> { webhook });

            webhook.Parameters.Equals(BsonDocument.Parse(json)).Should().BeTrue();
        }

        [Fact] // C14: the client-secret rule still runs on the other nodes of the same list
        public void Sanitize_WithAManualNode_StillStripsLegacyKeysFromOtherNodes()
        {
            var nodes = new List<NodeEntity> { ManualNode(BsonDocument.Parse("{\"x\":1}")), NodeEntity(LegacyParameters) };

            WorkflowProcessor.Sanitize(nodes);

            nodes[0].Parameters.Should().BeEmpty();
            ShouldHaveNoLegacyKeys(nodes[1].Parameters);
            nodes[1].Parameters["clientId"].AsString.Should().Be("c1");
        }

        [Fact] // C15
        public async Task Get_ReturnsEmptyParametersForAStoredManualNode()
        {
            _workflowRepository.Setup(r => r.GetWorkflowForViewAsync("tenant-wf", "wf1"))
                .ReturnsAsync(ManualWorkflow(ManualNode(BsonDocument.Parse("{\"authType\":\"none\"}"))));

            var result = await _workflowService.GetAsync("tenant-wf", new WorkflowGetRequestDto { WorkflowId = "wf1" });

            result.data!.Nodes[0].Parameters.EnumerateObject().Should().BeEmpty();
            result.data.Nodes[1].Parameters.GetProperty("authType").GetString().Should().Be("none");
            _workflowRepository.Verify(r => r.UpdateWorkflowAsync(It.IsAny<WorkflowEntity>()), Times.Never);
        }

        [Fact] // C15
        public async Task GetWorkflowByVersion_ReturnsEmptyParametersForAManualNodeInAnOlderVersion()
        {
            _workflowRepository.Setup(r => r.GetWorkflowAsync("tenant-wf", "wf1")).ReturnsAsync(Workflow());
            _workflowVersionRepository.Setup(r => r.GetWorkflowVersionForViewAsync("tenant-wf", "v1"))
                .ReturnsAsync(new WorkflowVersionEntity
                {
                    ItemId = "v1", WorkflowId = "wf1", TenantId = "tenant-wf", Name = "v",
                    Snapshot = ManualWorkflow(ManualNode(BsonDocument.Parse("{\"authType\":\"none\"}"))),
                });

            var result = await _workflowService.GetWorkflowByVersionAsync("tenant-wf", new GetWorkflowByVersionRequestDto { WorkflowId = "wf1", VersionId = "v1" });

            result.data!.Nodes[0].Parameters.EnumerateObject().Should().BeEmpty();
        }
    }
}
