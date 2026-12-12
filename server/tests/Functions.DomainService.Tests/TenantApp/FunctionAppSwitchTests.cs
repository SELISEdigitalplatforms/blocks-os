using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Audit;
using Functions.DomainService.TenantApp.Tenants;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The project switches (WebSockets, workflow function steps): old records read as on, a change is saved, audited and signalled.</summary>
    public sealed class FunctionAppSwitchTests
    {
        private const string Tenant = "TENANTA";
        private const string Actor = "u1";
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IFunctionAppChangeSignals> _signals = new();
        private readonly Mock<IFunctionAppAuditWriter> _audit = new();

        private FunctionAppSettingsService Service()
            => new(_tenants.Object, _signals.Object, _audit.Object);

        [Fact]
        public void ARecordWrittenBeforeTheSwitches_ReadsAsOn()
        {
            var old = BsonSerializer.Deserialize<FunctionAppTenantEntity>(new BsonDocument { { "_id", Tenant }, { "Version", 3L } });

            old.WebSocketsEnabled.Should().BeTrue();
            old.WorkflowStepEnabled.Should().BeTrue();
            FunctionAppSettingsService.View(old).WebSocketsEnabled.Should().BeTrue();
        }

        [Fact]
        public void TheSettingsView_ShowsNoPlatformNames()
        {
            var record = new FunctionAppTenantEntity { TenantId = Tenant, Namespace = FunctionAppConstants.NamespaceOf(Tenant), Version = 2 };

            var view = FunctionAppSettingsService.View(record);

            typeof(FunctionAppSettingsView).GetProperty("Namespace").Should().BeNull();
            view.ToString().Should().NotContain("fn-");
        }

        [Fact]
        public void TheStoredRecord_KeepsTheFieldNamesTheFunctionBeReads()
        {
            // The Function BE reads FunctionAppTenants read-only (config, secret names, paused functions, switches, plan):
            // a renamed property would silently cut it off.
            var record = new FunctionAppTenantEntity
            {
                TenantId = Tenant, Version = 5, Config = new() { ["a"] = "1" }, SecretNames = ["s"], PausedFunctions = ["f"],
                Plan = new FunctionAppPlan { Plan = "subscribed", MaxPods = 3, Size = new FunctionAppPlanSize { CpuRequest = "150m", CpuLimit = "200m", MemoryRequest = "300Mi", MemoryLimit = "400Mi" } },
                DeployedCommitId = "c1",
            }.ToBsonDocument();

            record.Names.Should().Contain(["_id", "Version", "Config", "SecretNames", "PausedFunctions", "WebSocketsEnabled", "WorkflowStepEnabled", "Plan", "DeployedCommitId"]);
            record["Plan"].AsBsonDocument.Names.Should().Equal("Plan", "MaxPods", "Size");
            record["Plan"]["Size"].AsBsonDocument.Names.Should().Equal("CpuRequest", "CpuLimit", "MemoryRequest", "MemoryLimit");
        }

        [Fact]
        public async Task TurningASwitchOff_IsSavedAuditedAndSignalledToThePods()
        {
            FunctionAppSettingsChange? saved = null;
            _tenants.Setup(t => t.UpdateSettingsAsync(Tenant, It.IsAny<FunctionAppSettingsChange>(), Actor, It.IsAny<CancellationToken>()))
                .Callback<string, FunctionAppSettingsChange, string?, CancellationToken>((_, c, _, _) => saved = c)
                .ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant, Version = 4, WebSocketsEnabled = false });
            IReadOnlyDictionary<string, string>? audited = null;
            _audit.Setup(a => a.WriteAsync(Tenant, "settings.changed", Actor, It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, string?, IReadOnlyDictionary<string, string>?, CancellationToken>((_, _, _, d, _) => audited = d)
                .Returns(Task.CompletedTask);

            var view = await Service().UpdateAsync(Tenant, new FunctionAppSettingsChange(WebSocketsEnabled: false), Actor);

            saved!.WebSocketsEnabled.Should().BeFalse();
            saved.WorkflowStepEnabled.Should().BeNull();
            view.WebSocketsEnabled.Should().BeFalse();
            view.WorkflowStepEnabled.Should().BeTrue();
            audited!["webSocketsEnabled"].Should().Be("False");
            audited["workflowStepEnabled"].Should().BeEmpty();
            _signals.Verify(s => s.ConfigChangedAsync(Tenant, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task AChangeBasedOnAnOlderVersion_Answers409_AndNothingIsSignalledOrAudited()
        {
            // The console and the CLI read the list, change one name and send the whole list with the version they read:
            // a change made meanwhile (another tab, the CLI) must not be lost, so the store refuses (returns null).
            FunctionAppSettingsChange? sent = null;
            _tenants.Setup(t => t.UpdateSettingsAsync(Tenant, It.IsAny<FunctionAppSettingsChange>(), Actor, It.IsAny<CancellationToken>()))
                .Callback<string, FunctionAppSettingsChange, string?, CancellationToken>((_, c, _, _) => sent = c)
                .ReturnsAsync((FunctionAppTenantEntity?)null);

            var act = () => Service().UpdateAsync(Tenant, new FunctionAppSettingsChange(PausedFunctions: ["orders"], ExpectedVersion: 7), Actor);

            var refused = (await act.Should().ThrowAsync<FunctionAppException>()).Which;
            refused.StatusCode.Should().Be(409);
            refused.Code.Should().Be("FN_CONFLICT");
            sent!.ExpectedVersion.Should().Be(7);
            _signals.Verify(s => s.ConfigChangedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            _audit.Verify(a => a.WriteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}
