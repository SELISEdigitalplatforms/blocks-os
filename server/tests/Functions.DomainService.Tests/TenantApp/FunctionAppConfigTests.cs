using FluentAssertions;
using Functions.DomainService.Services;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>One config entry at a time (limit, stale version, lost race), the config/secret status, and the deploy list findings.</summary>
    public sealed class FunctionAppConfigTests
    {
        private const string Tenant = "TENANTA";
        private const string Actor = "u1";
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<ISecretResolver> _secrets = new();
        private readonly Mock<IFunctionAppChangeSignals> _signals = new();
        private readonly FunctionAppConfigService _service;

        public FunctionAppConfigTests()
        {
            _service = new FunctionAppConfigService(_tenants.Object, _secrets.Object, _signals.Object, Mock.Of<IFunctionAppAuditWriter>());
        }

        private void Stored(FunctionAppTenantEntity tenant) => _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(tenant);

        private static FunctionAppTenantEntity Tenant5(Dictionary<string, string>? config = null, List<string>? secretNames = null)
            => new() { TenantId = Tenant, Version = 5, Config = config ?? [], SecretNames = secretNames ?? [] };

        [Fact]
        public async Task SetKey_ChangesOnlyThatKey_AndSignalsThePods()
        {
            Stored(Tenant5(new() { ["a"] = "1" }));
            Dictionary<string, string>? written = null;
            _tenants.Setup(t => t.ReplaceConfigAsync(Tenant, It.IsAny<Dictionary<string, string>>(), 5, Actor, It.IsAny<CancellationToken>()))
                .Callback<string, Dictionary<string, string>, long, string?, CancellationToken>((_, c, _, _, _) => written = c)
                .ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant, Version = 6 });

            var view = await _service.SetAsync(Tenant, "b", "2", 5, Actor);

            written.Should().BeEquivalentTo(new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" });
            view.Version.Should().Be(6);
            _signals.Verify(s => s.ConfigChangedAsync(Tenant, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task SetANewKey_PastTheLimit_IsRefused_ButAnExistingKeyCanChange()
        {
            var full = Enumerable.Range(0, 100).ToDictionary(i => $"k{i}", _ => "v");
            Stored(Tenant5(full));
            _tenants.Setup(t => t.ReplaceConfigAsync(Tenant, It.IsAny<Dictionary<string, string>>(), 5, Actor, It.IsAny<CancellationToken>())).ReturnsAsync(Tenant5(full));

            var act = () => _service.SetAsync(Tenant, "k100", "v", null, Actor);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            await _service.SetAsync(Tenant, "k1", "changed", null, Actor);
        }

        [Fact]
        public async Task SetWithAStaleVersion_Answers409_WithoutWriting()
        {
            Stored(Tenant5());

            var act = () => _service.SetAsync(Tenant, "a", "1", 4, Actor);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(409);
            _tenants.Verify(t => t.ReplaceConfigAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<long>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task LostRace_WithoutExpectedVersion_IsRetried_ThenGivesUpWith409()
        {
            Stored(Tenant5());
            _tenants.Setup(t => t.ReplaceConfigAsync(Tenant, It.IsAny<Dictionary<string, string>>(), 5, Actor, It.IsAny<CancellationToken>())).ReturnsAsync((FunctionAppTenantEntity?)null);

            var act = () => _service.RemoveAsync(Tenant, "a", null, Actor);

            // "a" is absent: nothing to remove, no write.
            (await act()).Version.Should().Be(5);
            var set = () => _service.SetAsync(Tenant, "a", "1", null, Actor);
            (await set.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(409);
            _tenants.Verify(t => t.ReplaceConfigAsync(Tenant, It.IsAny<Dictionary<string, string>>(), 5, Actor, It.IsAny<CancellationToken>()), Times.Exactly(3));
        }

        [Fact]
        public async Task Status_SecretIsSetOnlyWhenReadable_AndExactlyOneVaultSecretHasTheName()
        {
            Stored(Tenant5(new() { ["region"] = "eu" }, ["single", "twice", "missing"]));
            _secrets.Setup(s => s.FindIdsByNameAsync(It.IsAny<IReadOnlyCollection<string>>(), Tenant, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<string, IReadOnlyList<string>> { ["single"] = ["id1"], ["twice"] = ["id2", "id3"], ["missing"] = [] });

            var status = await _service.GetStatusAsync(Tenant, "region,other", "single,twice,missing,notListed");

            status.Config.ToDictionary(c => c.Key, c => c.Value.Set).Should().BeEquivalentTo(new Dictionary<string, bool> { ["region"] = true, ["other"] = false });
            status.Secrets.ToDictionary(c => c.Key, c => c.Value.Set).Should().BeEquivalentTo(
                new Dictionary<string, bool> { ["single"] = true, ["twice"] = false, ["missing"] = false, ["notListed"] = false });
        }

        [Fact]
        public async Task Status_SecretReason_TellsMissingNotAllowedAndDuplicateApart()
        {
            Stored(Tenant5(secretNames: ["single", "twice", "gone"]));
            _secrets.Setup(s => s.FindIdsByNameAsync(It.IsAny<IReadOnlyCollection<string>>(), Tenant, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<string, IReadOnlyList<string>> { ["single"] = ["id1"], ["twice"] = ["id2", "id3"], ["blocked"] = ["id4"], ["blockedTwice"] = ["id5", "id6"] });

            var status = await _service.GetStatusAsync(Tenant, null, "single,twice,gone,blocked,blockedTwice,unknown");

            status.Secrets.ToDictionary(c => c.Key, c => c.Value.Reason).Should().BeEquivalentTo(new Dictionary<string, string?>
            {
                ["single"] = "ok", ["twice"] = "duplicate", ["gone"] = "missing", ["blocked"] = "notAllowed", ["blockedTwice"] = "duplicate", ["unknown"] = "missing",
            });
            // A vault secret that exists but is not on the allow list is still not readable.
            status.Secrets["blocked"].Set.Should().BeFalse();
        }

        [Fact]
        public async Task Status_InvalidName_Answers400()
        {
            var act = () => _service.GetStatusAsync(Tenant, "bad name!", null);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public void DeployListItem_CarriesTheFirstBuildErrors_AndSurvivesABrokenReport()
        {
            var deploy = new FunctionAppDeployEntity { DeployId = "d1", TenantId = Tenant, Status = "failed" };
            var build = new FunctionAppBuildEntity
            {
                DeployId = "d1", Status = "failed", ErrorCount = 7,
                ReportJson = """{ "errors": [ { "code": "TS2304", "where": "functions/a.ts:3", "message": "Cannot find name", "fix": "Import it" }, 1, 2, 3, 4, 5, 6 ] }""",
            };

            var item = FunctionAppDeployListItem.Of(deploy, build);

            item.BuildStatus.Should().Be("failed");
            item.ErrorCount.Should().Be(7);
            item.Findings.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Code = "TS2304", Where = "functions/a.ts:3", Fix = "Import it" });
            FunctionAppDeployListItem.Of(deploy, new FunctionAppBuildEntity { ReportJson = "{ broken" }).Findings.Should().BeEmpty();
            FunctionAppDeployListItem.Of(deploy, null).BuildStatus.Should().BeNull();
        }

        [Fact]
        public void DeployListItem_ShowsTheNodeVersion_AndOldDeploysHaveNone()
        {
            FunctionAppDeployListItem.Of(new FunctionAppDeployEntity { DeployId = "d1", NodeVersion = "26.1.0" }, null).NodeVersion.Should().Be("26.1.0");
            FunctionAppDeployListItem.Of(new FunctionAppDeployEntity { DeployId = "d0" }, null).NodeVersion.Should().BeNull();
        }
    }
}
