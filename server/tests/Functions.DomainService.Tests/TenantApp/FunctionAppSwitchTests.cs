using FluentAssertions;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Service;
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
            => new(_tenants.Object, Mock.Of<ITenantLoginService>(), _signals.Object, _audit.Object);

        [Fact]
        public void ARecordWrittenBeforeTheSwitches_ReadsAsOn()
        {
            var old = BsonSerializer.Deserialize<FunctionAppTenantEntity>(new BsonDocument { { "_id", Tenant }, { "Version", 3L } });

            old.WebSocketsEnabled.Should().BeTrue();
            old.WorkflowStepEnabled.Should().BeTrue();
            FunctionAppSettingsService.View(old).WebSocketsEnabled.Should().BeTrue();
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
    }
}
