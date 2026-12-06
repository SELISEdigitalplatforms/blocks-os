using System.Net;
using System.Text.Json;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Packages;
using Functions.DomainService.TenantApp.Runtime;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>Deploy/control proxy and the npm search when the far side is down.</summary>
    public sealed class FunctionAppServiceTests
    {
        private const string Tenant = "TENANTA";
        private const string DeployId = "d1";
        private const string User = "u1";
        private const string Dayjs = "dayjs";
        private readonly Mock<IFunctionAppDeployRepository> _deploys = new();
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<ITenantLoginService> _logins = new();
        private readonly Mock<ITenantSnapshotPublisher> _snapshots = new();

        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
        }

        private static FunctionsServiceClient Client(Func<HttpRequestMessage, HttpResponseMessage> answer)
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new Handler(answer)));
            var tokens = new Mock<IOsServiceTokenIssuer>();
            tokens.Setup(t => t.Issue(It.IsAny<string?>())).Returns("jwt");
            var options = Options.Create(new FunctionAppOptions { Service = new FunctionAppOptions.ServiceOptions { BaseUrl = "https://service.test" } });
            return new FunctionsServiceClient(factory.Object, tokens.Object, options, NullLogger<FunctionsServiceClient>.Instance);
        }

        private FunctionAppDeployService Deploys(FunctionsServiceClient client) => new(client, Mock.Of<IBuildRequestComposer>(), _deploys.Object, new DeployPreparation(_logins.Object, _snapshots.Object), Mock.Of<IFunctionAppMonitorQueryRepository>());

        [Fact]
        public async Task ServiceDown_Answers503()
        {
            var service = Deploys(Client(_ => throw new HttpRequestException("connection refused")));

            var act = () => service.GetStatusAsync(Tenant, User);

            var error = (await act.Should().ThrowAsync<FunctionAppException>()).Which;
            error.StatusCode.Should().Be(503);
            error.Code.Should().Be(FunctionAppCodes.ServiceError);
        }

        [Fact]
        public async Task FunctionLogStream_OpensTheServiceStreamOfThatTenantAndFunction()
        {
            HttpRequestMessage? seen = null;
            var service = Deploys(Client(request =>
            {
                seen = request;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("event: ready\ndata: {}\n\n") };
            }));

            await using var stream = await service.OpenFunctionLogStreamAsync(Tenant, User, "send-mail");

            seen!.RequestUri!.AbsolutePath.Should().Be($"/v1/tenants/{Tenant}/functions/send-mail/logs/stream");
            (await new StreamReader(stream.Body).ReadToEndAsync()).Should().Contain("event: ready");
        }

        [Theory]
        [InlineData("../other")]
        [InlineData("Upper")]
        [InlineData("a/b")]
        [InlineData("")]
        public async Task FunctionLogStream_RefusesAnIdThatIsNotAFunctionId_BeforeAnyCall(string functionId)
        {
            var called = false;
            var service = Deploys(Client(_ =>
            {
                called = true;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }));

            var act = () => service.OpenFunctionLogStreamAsync(Tenant, User, functionId);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            called.Should().BeFalse();
        }

        [Fact]
        public async Task ServiceRefusal_KeepsItsStatusAndCode()
        {
            var service = Deploys(Client(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent("""{"code":"FN_NO_PREVIOUS_VERSION","message":"nothing to roll back to","fix":"","requestId":"r"}"""),
            }));

            var act = () => service.RollbackAsync(Tenant, User);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.Code.Should().Be("FN_NO_PREVIOUS_VERSION");
        }

        [Fact]
        public async Task DeployOfAnotherTenant_IsNotFound_AndNotAskedFromTheService()
        {
            _deploys.Setup(d => d.GetAsync(DeployId, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppDeployEntity { DeployId = DeployId, TenantId = "OTHER" });
            var called = false;
            var service = Deploys(Client(_ => { called = true; return new HttpResponseMessage(HttpStatusCode.OK); }));

            var act = () => service.GetDeployAsync(Tenant, User, DeployId);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(404);
            called.Should().BeFalse();
        }

        [Fact]
        public async Task Deploy_WhenTheTenantLoginsCannotBeIssued_SendsNothing()
        {
            _logins.Setup(l => l.GetOrIssueAsync(Tenant, It.IsAny<CancellationToken>()))
                .ThrowsAsync(FunctionAppException.Unavailable("The project logins are being issued; try again shortly."));
            var called = false;

            var act = () => Deploys(Client(_ => { called = true; return new HttpResponseMessage(HttpStatusCode.Accepted); })).DeployAsync(Tenant, User, "c1", null);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(503);
            called.Should().BeFalse();
            _deploys.Verify(d => d.InsertAsync(It.IsAny<FunctionAppDeployEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task DeployAndRollback_WriteTheSnapshotFirst_AndSendNothingWhenItCannotBeWritten(bool rollback)
        {
            _snapshots.Setup(s => s.PublishAsync(Tenant, It.IsAny<CancellationToken>())).ThrowsAsync(FunctionAppException.Unavailable("Redis is down."));
            var called = false;
            var service = Deploys(Client(_ => { called = true; return new HttpResponseMessage(HttpStatusCode.Accepted); }));

            var act = () => rollback ? service.RollbackAsync(Tenant, User) : service.DeployAsync(Tenant, User, "c1", null);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(503);
            called.Should().BeFalse("the pods start from the snapshot, so a deploy without one would leave them unable to start");
            _deploys.Verify(d => d.InsertAsync(It.IsAny<FunctionAppDeployEntity>(), It.IsAny<CancellationToken>()), Times.Never);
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
