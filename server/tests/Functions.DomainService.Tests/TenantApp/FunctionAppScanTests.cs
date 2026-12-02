using System.Net;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Scans;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>A code check that is never asked (workspace tests that are not about scans).</summary>
    internal sealed class NoCodeScans : IFunctionAppCodeScanService
    {
        public Task<string?> RequestAsync(string tenantId, string? userId, string commitId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<CodeScanView> GetAsync(string tenantId, string commitId, CancellationToken cancellationToken = default) => Task.FromResult(new CodeScanView(commitId, ScanStatus.None, [], 0));
        public Task<IReadOnlyDictionary<string, string>> GetStatusesAsync(string tenantId, IReadOnlyCollection<string> commitIds, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
    }

    /// <summary>Early security checks (warn only): which files are scanned, a service that is down, the package cache, stored results.</summary>
    public sealed class FunctionAppScanTests
    {
        private const string Tenant = "TENANTA";
        private const string User = "u1";
        private const string Orders = "functions/orders.ts";
        private const string Lodash = "lodash";
        private const string LodashVersion = "4.17.20";

        private static WorkspaceFileRef File(string path, string hash, int size = 10) => new() { Path = path, Hash = hash, Size = size };

        // ---------------------------------------------------------------- changed files

        [Fact]
        public void ChangedFiles_AreTheAddedOrChangedTsFiles_OnlyTheirs()
        {
            var parent = new[] { File(Orders, "h1"), File("lib/price.ts", "h2"), File("lib/gone.ts", "h3") };
            var commit = new[]
            {
                File(Orders, "h1"),                          // unchanged
                File("lib/price.ts", "h2b"),                 // changed
                File("functions/new.ts", "h4"),              // added
                File("package.json", "h5"),                  // not code
                File(".blocks/functions/new.json", "h6"),    // settings
                File("lib/types.d.ts", "h7"),                // declarations only
            };

            var picked = CodeScanFileSelector.Changed(commit, parent);

            picked.Select(f => f.Path).Should().BeEquivalentTo("functions/new.ts", "lib/price.ts");
        }

        [Fact]
        public void ChangedFiles_StopAtTheServiceLimit()
        {
            var commit = Enumerable.Range(0, 60).Select(i => File($"lib/f{i:D2}.ts", "h" + i)).ToList();

            CodeScanFileSelector.Changed(commit, null).Should().HaveCount(ScanLimits.MaxFiles);
        }

        // ---------------------------------------------------------------- service client

        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
        }

        private static FunctionAppScanClient Client(Func<HttpRequestMessage, HttpResponseMessage> answer)
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new Handler(answer)));
            var tokens = new Mock<IOsServiceTokenIssuer>();
            tokens.Setup(t => t.Issue(It.IsAny<string?>())).Returns("jwt");
            var options = Options.Create(new FunctionAppOptions { Service = new FunctionAppOptions.ServiceOptions { BaseUrl = "https://service.test" } });
            var service = new FunctionsServiceClient(factory.Object, tokens.Object, options, NullLogger<FunctionsServiceClient>.Instance);
            return new FunctionAppScanClient(service, NullLogger<FunctionAppScanClient>.Instance);
        }

        [Fact]
        public async Task ServiceDown_CodeScanIsUnavailable_NotAnError()
        {
            var outcome = await Client(_ => throw new HttpRequestException("connection refused")).ScanCodeAsync(Tenant, User, [new CodeScanFile(Orders, "x")]);

            outcome.Status.Should().Be(ScanStatus.Unavailable);
            outcome.Findings.Should().BeEmpty();
        }

        [Fact]
        public async Task ServiceWithoutTheScanApi_IsUnavailable()
        {
            var answer = await Client(_ => new HttpResponseMessage(HttpStatusCode.NotFound)).ScanPackagesAsync(Tenant, User, [new PackageRef(Lodash, LodashVersion)]);

            answer.Status.Should().Be(ScanStatus.Unavailable);
        }

        [Fact]
        public async Task CodeScan_ReadsTheFindingsOfTheService()
        {
            var client = Client(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"findings":[{"ruleId":"no-eval","severity":"error","path":"functions/orders.ts","line":3,"message":"Do not run text as code","fix":"Parse the input"}],"durationMs":42}"""),
            });

            var outcome = await client.ScanCodeAsync(Tenant, User, [new CodeScanFile(Orders, "eval(x)")]);

            outcome.Status.Should().Be(ScanStatus.Done);
            outcome.DurationMs.Should().Be(42);
            outcome.Findings.Should().ContainSingle().Which.Should().BeEquivalentTo(new { RuleId = "no-eval", Severity = "error", Path = Orders, Line = 3 });
        }

        // ---------------------------------------------------------------- package check

        private static PackageScanResult Verdict(string name, string version) => new(name, version, "high", 1, "4.17.21", "MIT", true, false, "known issue");

        [Fact]
        public async Task PackageCheck_SecondAsk_IsAnsweredFromTheCache()
        {
            var client = new Mock<IFunctionAppScanClient>();
            client.Setup(c => c.ScanPackagesAsync(Tenant, User, It.IsAny<IReadOnlyList<PackageRef>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PackageScanAnswer(ScanStatus.Done, [Verdict(Lodash, LodashVersion)]));
            var service = new FunctionAppPackageScanService(client.Object);

            await service.ScanAsync(Tenant, User, [new PackageRef(Lodash, LodashVersion)]);
            var second = await service.ScanAsync(Tenant, User, [new PackageRef(Lodash, LodashVersion)]);

            second.Status.Should().Be(ScanStatus.Done);
            second.Results.Should().ContainSingle().Which.FixedVersion.Should().Be("4.17.21");
            client.Verify(c => c.ScanPackagesAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IReadOnlyList<PackageRef>>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task PackageCheck_CacheIsPerProject()
        {
            var client = new Mock<IFunctionAppScanClient>();
            client.Setup(c => c.ScanPackagesAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IReadOnlyList<PackageRef>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PackageScanAnswer(ScanStatus.Done, [Verdict(Lodash, LodashVersion)]));
            var service = new FunctionAppPackageScanService(client.Object);

            await service.ScanAsync(Tenant, User, [new PackageRef(Lodash, LodashVersion)]);
            await service.ScanAsync("TENANTB", User, [new PackageRef(Lodash, LodashVersion)]);

            client.Verify(c => c.ScanPackagesAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IReadOnlyList<PackageRef>>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        }

        [Fact]
        public async Task PackageCheck_WhenTheServiceIsDown_SaysUnavailable_AndCachesNothing()
        {
            var client = new Mock<IFunctionAppScanClient>();
            client.SetupSequence(c => c.ScanPackagesAsync(Tenant, User, It.IsAny<IReadOnlyList<PackageRef>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PackageScanAnswer(ScanStatus.Unavailable, []))
                .ReturnsAsync(new PackageScanAnswer(ScanStatus.Done, [Verdict(Lodash, LodashVersion)]));
            var service = new FunctionAppPackageScanService(client.Object);

            var first = await service.ScanAsync(Tenant, User, [new PackageRef(Lodash, LodashVersion)]);
            var second = await service.ScanAsync(Tenant, User, [new PackageRef(Lodash, LodashVersion)]);

            first.Status.Should().Be(ScanStatus.Unavailable);
            second.Results.Should().ContainSingle();
        }

        [Fact]
        public async Task PackageCheck_OfMoreThan50Packages_IsRefused()
        {
            var service = new FunctionAppPackageScanService(Mock.Of<IFunctionAppScanClient>());
            var many = Enumerable.Range(0, 51).Select(i => new PackageRef($"pkg-{i}", "1.0.0")).ToList();

            var act = () => service.ScanAsync(Tenant, User, many);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        // ---------------------------------------------------------------- code scan of a commit

        private readonly Mock<IWorkspaceCommitRepository> _commits = new();
        private readonly Mock<IWorkspaceBlobRepository> _blobs = new();
        private readonly Mock<IFunctionAppScanClient> _client = new();
        private readonly Mock<IFunctionAppScanResultRepository> _results = new();
        private FunctionAppScanResultEntity? _saved;

        private CodeScanRunner Runner()
        {
            _results.Setup(r => r.SaveAsync(It.IsAny<FunctionAppScanResultEntity>(), It.IsAny<CancellationToken>()))
                .Callback<FunctionAppScanResultEntity, CancellationToken>((result, _) => _saved = result).Returns(Task.CompletedTask);
            return new CodeScanRunner(_commits.Object, _blobs.Object, _client.Object, _results.Object, NullLogger<CodeScanRunner>.Instance);
        }

        private void Commits(params WorkspaceCommitEntity[] commits)
        {
            foreach (var commit in commits)
                _commits.Setup(c => c.GetAsync(Tenant, commit.Id, It.IsAny<CancellationToken>())).ReturnsAsync(commit);
        }

        [Fact]
        public async Task CodeScan_SendsOnlyTheChangedFiles_AndStoresTheFindings()
        {
            Commits(
                new WorkspaceCommitEntity { Id = "p", TenantId = Tenant, Files = [File(Orders, "old"), File("lib/a.ts", "same")] },
                new WorkspaceCommitEntity { Id = "c", TenantId = Tenant, ParentId = "p", Files = [File(Orders, "new"), File("lib/a.ts", "same")] });
            _blobs.Setup(b => b.GetManyAsync(Tenant, It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<string, string> { ["new"] = "eval(x)" });
            IReadOnlyList<CodeScanFile>? sent = null;
            _client.Setup(c => c.ScanCodeAsync(Tenant, User, It.IsAny<IReadOnlyList<CodeScanFile>>(), It.IsAny<CancellationToken>()))
                .Callback<string, string?, IReadOnlyList<CodeScanFile>, CancellationToken>((_, _, files, _) => sent = files)
                .ReturnsAsync(new CodeScanOutcome(ScanStatus.Done, [new CodeScanFinding { RuleId = "no-eval", Path = Orders, Line = 1 }], 30));

            await Runner().RunAsync(new CodeScanJob(Tenant, "c", User));

            sent.Should().ContainSingle().Which.Should().Be(new CodeScanFile(Orders, "eval(x)"));
            _saved!.Status.Should().Be(ScanStatus.Done);
            _saved.CommitId.Should().Be("c");
            _saved.Findings.Should().ContainSingle().Which.RuleId.Should().Be("no-eval");
        }

        [Fact]
        public async Task CodeScan_WithNoChangedCode_IsDone_WithoutAskingTheService()
        {
            Commits(
                new WorkspaceCommitEntity { Id = "p", TenantId = Tenant, Files = [File(Orders, "same")] },
                new WorkspaceCommitEntity { Id = "c", TenantId = Tenant, ParentId = "p", Files = [File(Orders, "same"), File("package.json", "pk")] });

            await Runner().RunAsync(new CodeScanJob(Tenant, "c", User));

            _saved!.Status.Should().Be(ScanStatus.Done);
            _client.Verify(c => c.ScanCodeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IReadOnlyList<CodeScanFile>>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task CodeScan_WhenTheServiceIsDown_StoresUnavailable()
        {
            Commits(new WorkspaceCommitEntity { Id = "c", TenantId = Tenant, Files = [File(Orders, "h")] });
            _blobs.Setup(b => b.GetManyAsync(Tenant, It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<string, string> { ["h"] = "x" });
            _client.Setup(c => c.ScanCodeAsync(Tenant, User, It.IsAny<IReadOnlyList<CodeScanFile>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CodeScanOutcome(ScanStatus.Unavailable, [], 0));

            await Runner().RunAsync(new CodeScanJob(Tenant, "c", User));

            _saved!.Status.Should().Be(ScanStatus.Unavailable);
        }

        [Fact]
        public async Task CodeScan_ThatBreaks_StoresFailed_InsteadOfStayingPending()
        {
            _commits.Setup(c => c.GetAsync(Tenant, "c", It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("db down"));

            await Runner().RunAsync(new CodeScanJob(Tenant, "c", User));

            _saved!.Status.Should().Be(ScanStatus.Failed);
        }

        [Fact]
        public async Task AskingAScan_WhenTheStoreFails_NeverFailsTheCommit()
        {
            var results = new Mock<IFunctionAppScanResultRepository>();
            results.Setup(r => r.SaveAsync(It.IsAny<FunctionAppScanResultEntity>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
            var service = new FunctionAppCodeScanService(results.Object, Mock.Of<ICodeScanQueue>(), NullLogger<FunctionAppCodeScanService>.Instance);

            var status = await service.RequestAsync(Tenant, User, "c");

            status.Should().BeNull();
        }

        [Fact]
        public async Task AskingAScan_MarksItPending_AndQueuesIt()
        {
            var queue = new Mock<ICodeScanQueue>();
            queue.Setup(q => q.Enqueue(It.IsAny<CodeScanJob>())).Returns(true);
            var service = new FunctionAppCodeScanService(_results.Object, queue.Object, NullLogger<FunctionAppCodeScanService>.Instance);

            (await service.RequestAsync(Tenant, User, "c")).Should().Be(ScanStatus.Pending);

            queue.Verify(q => q.Enqueue(new CodeScanJob(Tenant, "c", User)), Times.Once);
        }
    }

    /// <summary>The stored results on a real Mongo: one document per commit, the latest status wins.</summary>
    public sealed class FunctionAppScanResultStoreTests(MongoIntegrationFixture mongo) : IClassFixture<MongoIntegrationFixture>
    {
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..10];

        [Fact]
        public async Task PendingThenDone_KeepsOneResult_WithTheFindings()
        {
            var store = new FunctionAppScanResultRepository(mongo.DbContextProvider);
            await store.SaveAsync(new FunctionAppScanResultEntity { TenantId = _tenant, CommitId = "c1", Status = ScanStatus.Pending, CreatedAt = DateTime.UtcNow });

            await store.SaveAsync(new FunctionAppScanResultEntity
            {
                TenantId = _tenant, CommitId = "c1", Status = ScanStatus.Done, CreatedAt = DateTime.UtcNow, DurationMs = 12,
                Findings = [new CodeScanFinding { RuleId = "no-eval", Path = "functions/a.ts", Line = 2 }],
            });

            var result = await store.GetAsync(_tenant, "c1");
            result!.Status.Should().Be(ScanStatus.Done);
            result.Findings.Should().ContainSingle();
            (await store.GetStatusesAsync(_tenant, ["c1", "c2"])).Should().Equal(new Dictionary<string, string> { ["c1"] = ScanStatus.Done });
        }
    }
}
