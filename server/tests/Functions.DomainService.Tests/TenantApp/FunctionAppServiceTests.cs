using System.Net;
using System.Text.Json;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Packages;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>Deploy/control proxy, the service's deploy callback, and the npm search when the far side is down.</summary>
    public sealed class FunctionAppServiceTests
    {
        private const string Tenant = "TENANTA";
        private const string CallbackToken = "callback-token-for-tests";
        private const string DeployId = "d1";
        private const string User = "u1";
        private const string Dayjs = "dayjs";
        private readonly Mock<IFunctionAppDeployRepository> _deploys = new();
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<ITenantLoginService> _logins = new();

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

        private FunctionAppDeployService Deploys(FunctionsServiceClient client) => new(client, Mock.Of<IBuildRequestComposer>(), _deploys.Object, _logins.Object, Mock.Of<IFunctionAppMonitorQueryRepository>());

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

        // ---------------------------------------------------------------- deploy callback

        private DeployCallbackService Callbacks(Mock<IFunctionAppLockfileRepository> lockfiles)
        {
            var auth = new ServiceCallerAuthenticator(Options.Create(new FunctionAppOptions { Service = new FunctionAppOptions.ServiceOptions { CallbackToken = CallbackToken } }));
            var stores = new DeployCallbackStores(Mock.Of<IFunctionAppMonitorRepository>(), lockfiles.Object, Mock.Of<IFunctionAppAuditWriter>());
            return new DeployCallbackService(auth, _deploys.Object, _tenants.Object, stores, NullLogger<DeployCallbackService>.Instance);
        }

        private static JsonElement Body(string tenantId = Tenant)
            => JsonDocument.Parse($$$"""{"deployId":"d1","tenantId":"{{{tenantId}}}","kind":"deploy","status":"succeeded","stage":"done","lockfile":"{}","report":{"status":"succeeded","errors":[],"warnings":[]}}""").RootElement;

        [Fact]
        public async Task Callback_WithAWrongToken_IsRefused()
        {
            var act = () => Callbacks(new()).HandleAsync("wrong", Body());

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(401);
        }

        [Fact]
        public async Task Callback_NamingAnotherTenant_IsRefused()
        {
            _deploys.Setup(d => d.GetAsync(DeployId, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppDeployEntity { DeployId = DeployId, TenantId = Tenant });

            var act = () => Callbacks(new()).HandleAsync(CallbackToken, Body("OTHER"));

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public async Task SuccessfulCallback_SetsTheLiveCommitAndLockfile_AndARepeatChangesNothing()
        {
            _deploys.Setup(d => d.GetAsync(DeployId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FunctionAppDeployEntity { DeployId = DeployId, TenantId = Tenant, CommitId = "c9", BuildId = "b1" });
            _deploys.SetupSequence(d => d.FinishAsync(DeployId, "succeeded", "done", null, It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
            var lockfiles = new Mock<IFunctionAppLockfileRepository>();
            var callbacks = Callbacks(lockfiles);

            await callbacks.HandleAsync(CallbackToken, Body());
            await callbacks.HandleAsync(CallbackToken, Body());

            _tenants.Verify(t => t.SetDeployedAsync(Tenant, "c9", It.IsAny<CancellationToken>()), Times.Once);
            lockfiles.Verify(l => l.SetAsync(Tenant, "{}", "b1", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData("26.1.0", "26.1.0")]
        [InlineData(" 22.4.1-rc.1 ", "22.4.1-rc.1")]
        [InlineData("26.1.0; rm -rf", null)]
        [InlineData("1111111111111111111111111111111111111", null)]
        public async Task Callback_KeepsTheNodeVersionOfTheBuild_AndDropsAnythingThatIsNotAVersion(string sent, string? stored)
        {
            _deploys.Setup(d => d.GetAsync(DeployId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FunctionAppDeployEntity { DeployId = DeployId, TenantId = Tenant, Kind = "rollback" });
            _deploys.Setup(d => d.FinishAsync(DeployId, "failed", "done", null, stored, It.IsAny<CancellationToken>())).ReturnsAsync(true);
            var body = JsonDocument.Parse($$$"""{"deployId":"d1","tenantId":"{{{Tenant}}}","status":"failed","stage":"done","nodeVersion":"{{{sent}}}"}""").RootElement;

            await Callbacks(new()).HandleAsync(CallbackToken, body);

            _deploys.Verify(d => d.FinishAsync(DeployId, "failed", "done", null, stored, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Callback_KeepsTheBuildLogAndSbom_ForTheDeployDetail()
        {
            _deploys.Setup(d => d.GetAsync(DeployId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FunctionAppDeployEntity { DeployId = DeployId, TenantId = Tenant, CommitId = "c9", BuildId = "b1" });
            _deploys.Setup(d => d.FinishAsync(DeployId, "failed", "done", null, It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            var monitor = new Mock<IFunctionAppMonitorRepository>();
            FunctionAppBuildEntity? stored = null;
            monitor.Setup(m => m.UpsertBuildAsync(Tenant, It.IsAny<FunctionAppBuildEntity>(), It.IsAny<CancellationToken>()))
                .Callback<string, FunctionAppBuildEntity, CancellationToken>((_, build, _) => stored = build);
            var auth = new ServiceCallerAuthenticator(Options.Create(new FunctionAppOptions { Service = new FunctionAppOptions.ServiceOptions { CallbackToken = CallbackToken } }));
            var callbacks = new DeployCallbackService(auth, _deploys.Object, _tenants.Object,
                new DeployCallbackStores(monitor.Object, Mock.Of<IFunctionAppLockfileRepository>(), Mock.Of<IFunctionAppAuditWriter>()), NullLogger<DeployCallbackService>.Instance);
            var body = JsonDocument.Parse($$$"""{"deployId":"d1","tenantId":"{{{Tenant}}}","status":"failed","stage":"done","log":"#1 started\n#5 package check failed","sbom":{"bomFormat":"CycloneDX","components":[{"name":"axios","version":"1.6.0"}]},"report":{"status":"failed","errors":[],"warnings":[]}}""").RootElement;

            await callbacks.HandleAsync(CallbackToken, body);

            stored!.Log.Should().Contain("#5 package check failed");
            stored.SbomJson.Should().Contain("CycloneDX");
        }

        [Fact]
        public void LongBuildLog_KeepsItsEnd()
        {
            var log = new string('a', DeployCallbackService.MaxLogChars) + "END";
            var body = JsonDocument.Parse(JsonSerializer.Serialize(new { log })).RootElement;

            var kept = DeployCallbackService.LogOf(body)!;

            kept.Length.Should().Be(DeployCallbackService.MaxLogChars);
            kept.Should().EndWith("END");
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
