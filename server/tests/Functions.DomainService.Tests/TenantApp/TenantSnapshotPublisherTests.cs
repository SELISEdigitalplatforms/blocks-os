using System.Text.Json;
using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Runtime;
using Functions.DomainService.TenantApp.Tenants;
using Moq;
using StackExchange.Redis;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// The tenant snapshot in the Blocks Redis (fnsys:snapshot:{t}) on a real Redis: written when missing or older, never
    /// over a newer one (also with two writers at once), and every change signal writes it before the pods are told.
    /// </summary>
    public sealed class TenantSnapshotPublisherTests(RunGrantRedisFixture redis) : IClassFixture<RunGrantRedisFixture>
    {
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..12];
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IBootstrapComposer> _composer = new();
        private long _version;

        private IDatabase Db => redis.Redis.GetDatabase();

        private TenantSnapshotPublisher Publisher()
        {
            var cache = new Mock<ICacheClient>();
            cache.Setup(c => c.CacheDatabase()).Returns(() => redis.Redis.GetDatabase());
            _tenants.Setup(t => t.GetAsync(_tenant, It.IsAny<CancellationToken>())).ReturnsAsync(() => new FunctionAppTenantEntity { TenantId = _tenant, Version = _version });
            _composer.Setup(c => c.ComposeSnapshotAsync(It.IsAny<FunctionAppTenantEntity>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((FunctionAppTenantEntity t, CancellationToken _) => new TenantSnapshot
                {
                    Tenant = new TenantInfo { TenantId = t.TenantId, Version = t.Version, Environment = "v" + t.Version },
                    SecretNames = ["API_KEY"],
                });
            return new TenantSnapshotPublisher(_tenants.Object, _composer.Object, cache.Object);
        }

        private async Task<(string Env, long Version)> StoredAsync()
        {
            using var doc = JsonDocument.Parse((string)(await Db.StringGetAsync(TenantSnapshotPublisher.Key(_tenant)))!);
            var tenant = doc.RootElement.GetProperty("tenant");
            return (tenant.GetProperty("environment").GetString()!, tenant.GetProperty("version").GetInt64());
        }

        [Fact]
        public async Task Missing_IsWritten_WithoutExpiry_AndWithoutLoginsOrKeys()
        {
            _version = 3;

            (await Publisher().PublishAsync(_tenant)).Should().BeTrue();

            (await StoredAsync()).Should().Be(("v3", 3L));
            (await Db.KeyTimeToLiveAsync(TenantSnapshotPublisher.Key(_tenant))).Should().BeNull("a snapshot has no TTL");
            var text = (string)(await Db.StringGetAsync(TenantSnapshotPublisher.Key(_tenant)))!;
            text.Should().NotContain("redis").And.NotContain("password").And.NotContain("sessionToken");
        }

        [Fact]
        public async Task NewerVersion_Replaces_AndEqualOrOlderIsNotWritten()
        {
            var publisher = Publisher();
            _version = 5;
            await publisher.PublishAsync(_tenant);

            _version = 6;
            (await publisher.PublishAsync(_tenant)).Should().BeTrue();
            _version = 6;
            (await publisher.PublishAsync(_tenant)).Should().BeFalse("equal version: idempotent");
            _version = 4;
            (await publisher.PublishAsync(_tenant)).Should().BeFalse("an older snapshot never replaces a newer one");

            (await StoredAsync()).Should().Be(("v6", 6L));
        }

        [Fact]
        public async Task UnreadableStoredValue_CountsAsOlder_AndIsReplaced()
        {
            await Db.StringSetAsync(TenantSnapshotPublisher.Key(_tenant), "not json");
            _version = 1;

            (await Publisher().PublishAsync(_tenant)).Should().BeTrue();

            (await StoredAsync()).Version.Should().Be(1);
        }

        [Fact]
        public async Task TwoWritersAtOnce_NeverLeaveTheOlderVersion()
        {
            var results = new List<Task>();
            for (long version = 1; version <= 40; version++)
            {
                // Each writer composes with its own version, as two replicas that read the tenant at different times.
                var composed = version;
                results.Add(Task.Run(async () =>
                {
                    var db = Db;
                    var json = JsonSerializer.Serialize(new TenantSnapshot { Tenant = new TenantInfo { TenantId = _tenant, Version = composed, Environment = "v" + composed } });
                    await db.ScriptEvaluateAsync(TenantSnapshotPublisher.WriteIfNewerScript, [TenantSnapshotPublisher.Key(_tenant)], [json, composed]);
                }));
            }
            await Task.WhenAll(results);

            (await StoredAsync()).Version.Should().Be(40);
        }

        [Fact]
        public async Task TenantWithoutAFunctionAppRecord_WritesNothing()
        {
            var cache = new Mock<ICacheClient>();
            cache.Setup(c => c.CacheDatabase()).Returns(() => redis.Redis.GetDatabase());
            var publisher = new TenantSnapshotPublisher(Mock.Of<IFunctionAppTenantRepository>(), _composer.Object, cache.Object);

            (await publisher.PublishAsync(_tenant)).Should().BeFalse();

            (await Db.KeyExistsAsync(TenantSnapshotPublisher.Key(_tenant))).Should().BeFalse();
        }

        [Fact]
        public async Task ChangeSignal_WritesTheSnapshotFirst_AndWhenItFailsNoSignalGoesOut()
        {
            var order = new List<string>();
            var publisher = new Mock<ITenantSnapshotPublisher>();
            publisher.Setup(p => p.PublishAsync(_tenant, It.IsAny<CancellationToken>()))
                .Returns(async () => { order.Add("snapshot:" + await Db.StreamLengthAsync(FunctionAppConstants.ChangeStream(_tenant))); return true; });
            var tenantRedis = new Mock<ITenantRedis>();
            tenantRedis.Setup(t => t.Database()).Returns(() => redis.Redis.GetDatabase());
            var signals = new FunctionAppChangeSignals(tenantRedis.Object, publisher.Object);

            await signals.ConfigChangedAsync(_tenant);

            order.Should().Equal("snapshot:0");
            (await Db.StreamLengthAsync(FunctionAppConstants.ChangeStream(_tenant))).Should().Be(1, "the signal follows the snapshot");

            publisher.Setup(p => p.PublishAsync(_tenant, It.IsAny<CancellationToken>())).ThrowsAsync(FunctionAppException.Unavailable("down"));
            var act = () => signals.LoginsRotatedAsync(_tenant, 9);
            await act.Should().ThrowAsync<FunctionAppException>();
            (await Db.StreamLengthAsync(FunctionAppConstants.ChangeStream(_tenant))).Should().Be(1, "no signal without the snapshot the pods would fetch");
        }
    }
}
