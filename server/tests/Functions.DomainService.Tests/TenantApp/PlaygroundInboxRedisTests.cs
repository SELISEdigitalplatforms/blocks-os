using System.Net;
using System.Net.Sockets;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Actions;
using Functions.DomainService.TenantApp.Audit;
using Functions.DomainService.TenantApp.Playground;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StackExchange.Redis;
using Blocks.Genesis;
using Testcontainers.Redis;
using Workflow.DomainService.Actions;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// Playground "Send an Action" on a real Redis (bug 2026-12-12, dev: a bare 500 "The run could not be started"):
    /// a tenant Redis that cannot be reached, or a login that may not add, answers a plain 503; a Redis that comes
    /// back is used again without a restart; a working one gets the item in the shape the pods read.
    /// </summary>
    public sealed class PlaygroundInboxRedisTests : IAsyncDisposable
    {
        private const string Tenant = "TENANTA";
        private const string Action = "iam.user.created";
        private static readonly string LoginKey = Guid.NewGuid().ToString("N");
        private readonly List<IAsyncDisposable> _cleanup = [];

        public async ValueTask DisposeAsync()
        {
            foreach (var item in _cleanup) await item.DisposeAsync();
        }

        [Fact]
        public async Task UnreachableRedis_Answers503_ThenWorksOnceRedisIsUp_WithoutARestart()
        {
            var port = FreePort();
            using var redis = TenantRedisAt($"127.0.0.1:{port},connectTimeout=500,syncTimeout=1000,asyncTimeout=1000");
            var runs = Runs(redis);

            var refused = await Assert.ThrowsAsync<FunctionAppException>(() => Send(runs));
            refused.StatusCode.Should().Be(503);
            refused.Message.Should().Contain("cannot be reached");

            var container = new RedisBuilder("redis:7.4-alpine").WithPortBinding(port, 6379).Build();
            _cleanup.Add(container);
            await container.StartAsync();

            var sent = await EventuallyAsync(() => Send(runs));
            sent.RequestId.Should().StartWith("pg-");
        }

        [Fact]
        public async Task LoginThatMayNotAdd_Answers503ThatSaysSo()
        {
            var container = await StartedRedisAsync();
            using var redis = LoginOn(container, "no-xadd", "-@all", "+@connection", "+info", "+xlen");

            var refused = await Assert.ThrowsAsync<FunctionAppException>(() => Send(Runs(redis)));

            refused.StatusCode.Should().Be(503);
            refused.Message.Should().Contain("writer login may not add");
        }

        [Fact]
        public async Task LoginWithoutPingOrEcho_Answers503_BecauseTheClientCannotFinishConnecting()
        {
            // The client's connect handshake needs ECHO or PING (or TIME); a login with only XADD never becomes usable.
            var container = await StartedRedisAsync();
            using var redis = LoginOn(container, "bare", "-@all", "+xadd", "+xlen");

            var refused = await Assert.ThrowsAsync<FunctionAppException>(() => Send(Runs(redis)));

            refused.StatusCode.Should().Be(503);
            refused.Message.Should().Contain("cannot be reached");
        }

        [Fact]
        public async Task XaddOnlyLogin_WritesTheActionItem_InThePodsShape()
        {
            var container = await StartedRedisAsync();
            using var redis = LoginOn(container, "xadd-only", "-@all", "+@connection", "+info", "+xadd");

            var sent = await Send(Runs(redis), """{"userId":"u-9","extra":"dropped"}""");

            using var admin = await ConnectionMultiplexer.ConnectAsync(container.GetConnectionString());
            var entry = (await admin.GetDatabase().StreamRangeAsync(FunctionAppConstants.InboxStream(Tenant))).Single();
            var fields = entry.Values.ToDictionary(v => v.Name.ToString(), v => v.Value.ToString());
            fields["type"].Should().Be("action");
            fields["functionId"].Should().Be("schedule");
            fields["requestId"].Should().Be(sent.RequestId);
            fields["idempotencyKey"].Should().Be("playground." + sent.RequestId);
            fields["attempt"].Should().Be("0");
            fields["payload"].Should().Contain($"\"action\":\"{Action}\"").And.Contain("\"data\":{\"userId\":\"u-9\"}").And.NotContain("extra");
        }

        private async Task<RedisContainer> StartedRedisAsync()
        {
            var container = new RedisBuilder("redis:7.4-alpine").Build();
            _cleanup.Add(container);
            await container.StartAsync();
            return container;
        }

        private static TenantRedis LoginOn(RedisContainer container, string user, params string[] rules)
        {
            using (var admin = ConnectionMultiplexer.Connect(container.GetConnectionString() + ",allowAdmin=true"))
            {
                admin.GetServers()[0].Execute("ACL", ["SETUSER", user, "on", ">" + LoginKey, "resetkeys", "~fn:*", .. rules]);
            }
            var options = ConfigurationOptions.Parse(container.GetConnectionString());
            options.User = user;
            options.Password = LoginKey;
            options.ConnectTimeout = 1000;
            options.AsyncTimeout = 2000;
            return TenantRedisAt(options.ToString(includePassword: true));
        }

        private static TenantRedis TenantRedisAt(string connection) => new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [TenantRedis.WriterConnectionKey] = connection })
            .Build());

        private static Task<PlaygroundSent> Send(PlaygroundRunService runs, string payload = "{}") =>
            runs.SendActionAsync(Tenant, "u1", new PlaygroundActionBody("schedule", Action, payload));

        private static PlaygroundRunService Runs(ITenantRedis redis)
        {
            var tenants = new Mock<IFunctionAppTenantRepository>();
            tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant, DeployedCommitId = "c1" });
            var commits = new Mock<IWorkspaceCommitRepository>();
            commits.Setup(c => c.GetAsync(Tenant, "c1", It.IsAny<CancellationToken>())).ReturnsAsync(new WorkspaceCommitEntity
            {
                Id = "c1",
                Files = [new WorkspaceFileRef { Path = "functions/schedule.ts", Hash = "s1" }, new WorkspaceFileRef { Path = ".blocks/functions/schedule.json", Hash = "h1" }],
            });
            var blobs = new Mock<IWorkspaceBlobRepository>();
            blobs.Setup(b => b.GetManyAsync(Tenant, It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<string, string> { ["h1"] = $$"""{ "triggers": ["action"], "actions": ["{{Action}}"] }""" });
            var actions = new Mock<IActionsRepository>();
            actions.Setup(a => a.FindAsync(Action, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ActionDefinition { Name = Action, Function = true, Payload = new() { ["userId"] = "string" } });
            var writer = new TenantInboxWriter(redis, NullLogger<TenantInboxWriter>.Instance);
            return new PlaygroundRunService(tenants.Object, commits.Object, blobs.Object, writer, Mock.Of<IFunctionAppAuditWriter>(), actions.Object,
                NullLogger<PlaygroundRunService>.Instance);
        }

        /// <summary>The client reconnects in the background; tries for up to 15 s.</summary>
        private static async Task<T> EventuallyAsync<T>(Func<Task<T>> call)
        {
            var until = DateTime.UtcNow.AddSeconds(15);
            while (true)
            {
                try
                {
                    return await call();
                }
                catch (FunctionAppException) when (DateTime.UtcNow < until)
                {
                    await Task.Delay(250);
                }
            }
        }

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }
}
