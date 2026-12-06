using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Packages;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The plan OS keeps (OS never calls the service) and the npm search when the registry is down.</summary>
    public sealed class FunctionAppServiceTests
    {
        private const string Tenant = "TENANTA";
        private const string User = "u1";
        private const string Dayjs = "dayjs";
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IFunctionAppAuditWriter> _audit = new();

        private FunctionAppPlanService Plans() => new(_tenants.Object, _audit.Object);

        [Fact]
        public async Task Plan_IsStored_AndAudited_FreeAlwaysOnePod()
        {
            FunctionAppPlan? stored = null;
            _tenants.Setup(t => t.SetPlanAsync(Tenant, It.IsAny<FunctionAppPlan>(), User, It.IsAny<CancellationToken>()))
                .Callback<string, FunctionAppPlan, string?, CancellationToken>((_, plan, _, _) => stored = plan)
                .ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant });

            var answer = await Plans().SetAsync(Tenant, User, new FunctionAppPlan { Plan = "free", MaxPods = 5 });

            answer.MaxPods.Should().Be(1);
            stored!.MaxPods.Should().Be(1);
            _audit.Verify(a => a.WriteAsync(Tenant, "plan.changed", User, It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData("gold", null, "150m", "300Mi")]
        [InlineData("subscribed", 0, "150m", "300Mi")]
        [InlineData("subscribed", 51, "150m", "300Mi")]
        [InlineData("subscribed", 3, "lots", "300Mi")]
        [InlineData("subscribed", 3, "150m", "300MB")]
        public async Task Plan_ThatIsNotValid_IsRefused_AndNothingIsStored(string name, int? pods, string cpu, string memory)
        {
            var plan = new FunctionAppPlan { Plan = name, MaxPods = pods, Size = new FunctionAppPlanSize { CpuRequest = cpu, CpuLimit = cpu, MemoryRequest = memory, MemoryLimit = memory } };

            var act = () => Plans().SetAsync(Tenant, User, plan);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            _tenants.Verify(t => t.SetPlanAsync(It.IsAny<string>(), It.IsAny<FunctionAppPlan>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        // ---------------------------------------------------------------- npm

        private static NpmPackageService Npm(Mock<INpmRegistryClient> client)
            => new(client.Object, Options.Create(new FunctionAppOptions()), NullLogger<NpmPackageService>.Instance);

        [Fact]
        public async Task NpmRegistryDown_Answers503()
        {
            var client = new Mock<INpmRegistryClient>();
            client.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException("timeout"));

            var act = () => Npm(client).SearchAsync(Dayjs, 10);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.Code.Should().Be(FunctionAppCodes.RegistryError);
        }

        [Theory]
        [InlineData("../../-/user/org.couchdb.user:x")]
        [InlineData("Upper")]
        [InlineData("@scope/../evil")]
        public async Task PackageNamesThatAreNotNpmNames_AreRefusedBeforeAnyCall(string name)
        {
            var client = new Mock<INpmRegistryClient>(MockBehavior.Strict);

            var act = () => Npm(client).GetVersionsAsync(name);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public async Task Search_ReturnsNameVersionLicenseAndDownloads_AndIsCached()
        {
            var client = new Mock<INpmRegistryClient>();
            client.Setup(c => c.GetAsync(It.IsAny<string>(), false, It.IsAny<CancellationToken>())).ReturnsAsync(
                """{"objects":[{"package":{"name":"dayjs","version":"1.11.10","description":"dates","license":"MIT"},"downloads":{"weekly":100,"monthly":400}}]}""");
            var npm = Npm(client);

            var hits = await npm.SearchAsync(Dayjs, 5);
            await npm.SearchAsync(Dayjs, 5);

            hits.Should().ContainSingle().Which.Should().Be(new NpmPackageHit(Dayjs, "1.11.10", "dates", "MIT", 100, 400));
            client.Verify(c => c.GetAsync(It.IsAny<string>(), false, It.IsAny<CancellationToken>()), Times.Once);
        }
    }
}
