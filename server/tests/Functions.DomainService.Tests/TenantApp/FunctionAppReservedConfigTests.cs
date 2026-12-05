using FluentAssertions;
using Functions.DomainService.Nodes;
using Functions.DomainService.Services;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Tenants;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// Reserved config keys (<c>classic.*</c>, the old-function workflow step key): users never see their values and cannot
    /// set, change or remove them, a user's whole-config save keeps them, and only the server makes the workflow key.
    /// </summary>
    public sealed class FunctionAppReservedConfigTests
    {
        private const string Tenant = "TENANTA";
        private const string Actor = "u1";
        private const string Key = ClassicWorkflowSignature.KeyConfig;
        private static readonly string ValidKey = ClassicWorkflowSignature.NewKeyText();

        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IFunctionAppChangeSignals> _signals = new();

        private FunctionAppSettingsService Settings()
            => new(_tenants.Object, Mock.Of<ITenantLoginService>(), _signals.Object, Mock.Of<IFunctionAppAuditWriter>());

        private FunctionAppConfigService Config()
            => new(_tenants.Object, Mock.Of<ISecretResolver>(), _signals.Object, Mock.Of<IFunctionAppAuditWriter>());

        private static FunctionAppTenantEntity Stored(long version, Dictionary<string, string> config)
            => new() { TenantId = Tenant, Version = version, Config = config };

        private List<Dictionary<string, string>> CaptureReplace(long version, FunctionAppTenantEntity? answer)
        {
            var written = new List<Dictionary<string, string>>();
            _tenants.Setup(t => t.ReplaceConfigAsync(Tenant, It.IsAny<Dictionary<string, string>>(), version, Actor, It.IsAny<CancellationToken>()))
                .Callback<string, Dictionary<string, string>, long, string?, CancellationToken>((_, c, _, _, _) => written.Add(c))
                .ReturnsAsync(answer);
            return written;
        }

        [Fact]
        public async Task SettingsRead_LeavesOutTheReservedKeys()
        {
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(Stored(5, new() { ["region"] = "eu", [Key] = ValidKey }));

            var view = await Settings().GetAsync(Tenant);

            view.Config.Should().BeEquivalentTo(new Dictionary<string, string> { ["region"] = "eu" });
        }

        [Theory]
        [InlineData(Key)]
        [InlineData("Classic.other")]
        public async Task SetOrRemoveAReservedKey_Answers400_WithoutWriting(string key)
        {
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(Stored(5, new() { [Key] = ValidKey }));

            var set = () => Config().SetAsync(Tenant, key, "mine", null, Actor);
            var remove = () => Config().RemoveAsync(Tenant, key, null, Actor);

            (await set.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            (await remove.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            _tenants.Verify(t => t.ReplaceConfigAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<long>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task WholeConfigSave_WithAReservedKey_Answers400_WithoutWriting()
        {
            var act = () => Settings().UpdateAsync(Tenant, new FunctionAppSettingsChange(Config: new Dictionary<string, string> { [Key] = "mine" }), Actor);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            _tenants.Verify(t => t.ReplaceConfigAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<long>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            _tenants.Verify(t => t.UpdateSettingsAsync(It.IsAny<string>(), It.IsAny<FunctionAppSettingsChange>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task WholeConfigSave_KeepsTheStoredReservedKey_AndSavesTheOtherFields()
        {
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(Stored(5, new() { ["old"] = "1", [Key] = ValidKey }));
            var written = CaptureReplace(5, Stored(6, new() { ["new"] = "2", [Key] = ValidKey }));
            FunctionAppSettingsChange? rest = null;
            _tenants.Setup(t => t.UpdateSettingsAsync(Tenant, It.IsAny<FunctionAppSettingsChange>(), Actor, It.IsAny<CancellationToken>()))
                .Callback<string, FunctionAppSettingsChange, string?, CancellationToken>((_, c, _, _) => rest = c)
                .ReturnsAsync(Stored(7, new() { ["new"] = "2", [Key] = ValidKey }));

            var view = await Settings().UpdateAsync(Tenant, new FunctionAppSettingsChange(Config: new Dictionary<string, string> { ["new"] = "2" }, PausedFunctions: ["f1"]), Actor);

            written.Should().ContainSingle().Which.Should().BeEquivalentTo(new Dictionary<string, string> { ["new"] = "2", [Key] = ValidKey });
            rest!.Config.Should().BeNull("the config is already saved by compare-and-swap");
            rest.PausedFunctions.Should().Equal("f1");
            view.Config.Should().BeEquivalentTo(new Dictionary<string, string> { ["new"] = "2" });
            _signals.Verify(s => s.ConfigChangedAsync(Tenant, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task WholeConfigSave_LostRace_ReadsAgain_AndKeepsAKeyMadeMeanwhile()
        {
            _tenants.SetupSequence(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Stored(5, []))
                .ReturnsAsync(Stored(6, new() { [Key] = ValidKey }));
            CaptureReplace(5, null);
            var second = CaptureReplace(6, Stored(7, new() { ["a"] = "1", [Key] = ValidKey }));

            await Settings().UpdateAsync(Tenant, new FunctionAppSettingsChange(Config: new Dictionary<string, string> { ["a"] = "1" }), Actor);

            second.Should().ContainSingle().Which.Should().BeEquivalentTo(new Dictionary<string, string> { ["a"] = "1", [Key] = ValidKey });
            _tenants.Verify(t => t.UpdateSettingsAsync(It.IsAny<string>(), It.IsAny<FunctionAppSettingsChange>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task EnsureWorkflowKey_MakesAValidKey_WhenNoneOrABrokenOneIsStored_AndNeverReturnsIt()
        {
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(Stored(5, new() { ["a"] = "1", [Key] = "short" }));
            var written = CaptureReplace(5, Stored(6, new() { ["a"] = "1", [Key] = ValidKey }));

            var view = await Config().EnsureWorkflowKeyAsync(Tenant, Actor);

            var saved = written.Should().ContainSingle().Subject;
            saved["a"].Should().Be("1");
            ClassicWorkflowSignature.KeyOf(saved).Should().NotBeNull();
            view.Config.Should().NotContainKey(Key);
            _signals.Verify(s => s.ConfigChangedAsync(Tenant, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task EnsureWorkflowKey_KeepsAValidStoredKey_WithoutWriting()
        {
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(Stored(5, new() { [Key] = ValidKey }));

            var view = await Config().EnsureWorkflowKeyAsync(Tenant, Actor);

            view.Version.Should().Be(5);
            _tenants.Verify(t => t.ReplaceConfigAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<long>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}
