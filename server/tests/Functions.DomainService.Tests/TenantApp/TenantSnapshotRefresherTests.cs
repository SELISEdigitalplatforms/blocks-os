using System.Text.Json;
using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Runtime;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StackExchange.Redis;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// A project change shows in the snapshot the same way a function app change does: version up, snapshot written, pods told.
    /// Real Redis for the stored snapshot; the composer reads the project it is handed.
    /// </summary>
    public sealed class TenantSnapshotRefresherTests(RunGrantRedisFixture redis) : IClassFixture<RunGrantRedisFixture>
    {
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..12];
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IFunctionAppChangeSignals> _signals = new();
        private long _version = 3;

        private IDatabase Db => redis.Redis.GetDatabase();

        private (TenantSnapshotRefresher Refresher, TenantSnapshotPublisher Publisher) Build()
        {
            var cache = new Mock<ICacheClient>();
            cache.Setup(c => c.CacheDatabase()).Returns(() => redis.Redis.GetDatabase());
            _tenants.Setup(t => t.GetAsync(_tenant, It.IsAny<CancellationToken>())).ReturnsAsync(() => new FunctionAppTenantEntity { TenantId = _tenant, Version = _version });
            _tenants.Setup(t => t.BumpVersionAsync(_tenant, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new FunctionAppTenantEntity { TenantId = _tenant, Version = ++_version });
            var composer = new Mock<IBootstrapComposer>();
            composer.Setup(c => c.ComposeSnapshotAsync(It.IsAny<FunctionAppTenantEntity>(), It.IsAny<Tenant?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((FunctionAppTenantEntity t, Tenant? project, CancellationToken _) => new TenantSnapshot
                {
                    Tenant = new TenantInfo { TenantId = t.TenantId, Version = t.Version, IsDisabled = project?.IsDisabled ?? false, Environment = project?.Environment ?? "dev" },
                });
            var publisher = new TenantSnapshotPublisher(_tenants.Object, composer.Object, cache.Object);
            return (new TenantSnapshotRefresher(_tenants.Object, composer.Object, publisher, _signals.Object), publisher);
        }

        private static Tenant Project(string id, bool disabled = false, string? environment = null) => new()
        {
            TenantId = id, IsDisabled = disabled, Environment = environment,
            DbConnectionString = "mongodb://db.example",
            JwtTokenParameters = new JwtTokenParameters { PrivateCertificatePassword = "test", IssueDate = DateTime.UtcNow },
        };

        private async Task<JsonElement> StoredAsync() => JsonDocument.Parse((string)(await Db.StringGetAsync(TenantSnapshotPublisher.Key(_tenant)))!).RootElement.GetProperty("tenant");

        [Fact]
        public async Task Disabling_TheProject_ShowsInTheSnapshot_WithARaisedVersion_AndASignal()
        {
            var (refresher, _) = Build();
            await refresher.RefreshAsync(_tenant, Project(_tenant));
            (await StoredAsync()).GetProperty("isDisabled").GetBoolean().Should().BeFalse();

            await refresher.RefreshAsync(_tenant, Project(_tenant, disabled: true));

            var stored = await StoredAsync();
            stored.GetProperty("isDisabled").GetBoolean().Should().BeTrue();
            stored.GetProperty("version").GetInt64().Should().Be(4);
            _signals.Verify(s => s.ConfigChangedAsync(_tenant, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task SameContent_ChangesNothing_NoVersionBumpAndNoSignal()
        {
            var (refresher, _) = Build();
            await refresher.RefreshAsync(_tenant);

            (await refresher.RefreshAsync(_tenant)).Should().BeFalse();

            _tenants.Verify(t => t.BumpVersionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            _signals.VerifyNoOtherCalls();
            (await StoredAsync()).GetProperty("version").GetInt64().Should().Be(3);
        }

        [Fact]
        public async Task DifferentContentAtTheSameVersion_IsNeverRewrittenInPlace_TheVersionRisesFirst()
        {
            var (refresher, publisher) = Build();
            await publisher.WriteAsync(new TenantSnapshot { Tenant = new TenantInfo { TenantId = _tenant, Version = 3, Environment = "old" } });

            await refresher.RefreshAsync(_tenant, Project(_tenant, environment: "new"));

            var stored = await StoredAsync();
            (stored.GetProperty("environment").GetString(), stored.GetProperty("version").GetInt64()).Should().Be(("new", 4L));
        }

        [Fact]
        public async Task SameContentUnderAnOlderVersion_IsUpdatedWithoutABump()
        {
            var (refresher, publisher) = Build();
            await publisher.WriteAsync(new TenantSnapshot { Tenant = new TenantInfo { TenantId = _tenant, Version = 1, Environment = "dev" } });

            await refresher.RefreshAsync(_tenant);

            (await StoredAsync()).GetProperty("version").GetInt64().Should().Be(3);
            _tenants.Verify(t => t.BumpVersionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task TenantWithoutAFunctionAppRecord_IsLeftAlone()
        {
            var (refresher, _) = Build();
            _tenants.Setup(t => t.GetAsync(_tenant, It.IsAny<CancellationToken>())).ReturnsAsync((FunctionAppTenantEntity?)null);

            (await refresher.RefreshAsync(_tenant)).Should().BeFalse();

            (await Db.KeyExistsAsync(TenantSnapshotPublisher.Key(_tenant))).Should().BeFalse();
        }

        // ---- the update channel -----------------------------------------------------------------------------------

        private TenantUpdateSubscriber Subscriber(Mock<ITenantSnapshotRefresher> refresher, string? root = null)
            => new(Mock.Of<ICacheClient>(), refresher.Object, _tenants.Object,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["RootTenantId"] = root }).Build(), NullLogger<TenantUpdateSubscriber>.Instance)
            { Pause = (_, _) => Task.CompletedTask };

        private static TenantCacheUpdateMessage Upsert(string id, bool disabled = false) => new() { Tenant = Project(id, disabled) };

        [Fact]
        public async Task AProjectUpdateMessage_RefreshesThatTenantFromTheAnnouncedProject()
        {
            var refresher = new Mock<ITenantSnapshotRefresher>();

            await Subscriber(refresher).HandleAsync(Upsert(_tenant, disabled: true), CancellationToken.None);

            refresher.Verify(r => r.RefreshAsync(_tenant, It.Is<Tenant?>(p => p!.IsDisabled), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ARootProjectUpdate_RefreshesEveryFunctionAppTenant()
        {
            var refresher = new Mock<ITenantSnapshotRefresher>();
            _tenants.Setup(t => t.ListTenantIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(["ROOT", "A", "B"]);

            await Subscriber(refresher, root: "ROOT").HandleAsync(Upsert("ROOT"), CancellationToken.None);

            foreach (var id in new[] { "ROOT", "A", "B" }) refresher.Verify(r => r.RefreshAsync(id, It.IsAny<Tenant?>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task AFailingRefresh_IsTriedThreeTimes_ThenLogged_AndOtherMessagesGoOn()
        {
            var refresher = new Mock<ITenantSnapshotRefresher>();
            refresher.Setup(r => r.RefreshAsync(_tenant, It.IsAny<Tenant?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

            await Subscriber(refresher).HandleAsync(Upsert(_tenant), CancellationToken.None);

            refresher.Verify(r => r.RefreshAsync(_tenant, It.IsAny<Tenant?>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
        }

        [Fact]
        public async Task OnlyUpsertsOfAProject_AreQueued()
        {
            var refresher = new Mock<ITenantSnapshotRefresher>();
            var subscriber = Subscriber(refresher);
            subscriber.Enqueue("not json");
            subscriber.Enqueue(JsonSerializer.Serialize(new TenantCacheUpdateMessage { TenantId = _tenant, Action = "remove" }));
            subscriber.Enqueue(JsonSerializer.Serialize(Upsert(_tenant)));
            using var stop = new CancellationTokenSource();

            await subscriber.StartAsync(stop.Token);
            for (var i = 0; i < 50 && !Invoked(refresher); i++) await Task.Delay(50);
            await subscriber.StopAsync(CancellationToken.None);

            refresher.Verify(r => r.RefreshAsync(_tenant, It.IsAny<Tenant?>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        private static bool Invoked(Mock<ITenantSnapshotRefresher> refresher)
            => refresher.Invocations.Any(i => i.Method.Name == nameof(ITenantSnapshotRefresher.RefreshAsync));
    }
}
