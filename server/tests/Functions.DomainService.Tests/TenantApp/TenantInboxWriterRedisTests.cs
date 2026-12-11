using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Actions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// The inbox writer on a real Redis with ACL users: today's writer login (XADD only) still writes and skips the cap
    /// and the write-once marker; the login with the asked ACL change caps the inbox and writes each key once.
    /// </summary>
    public sealed class TenantInboxWriterRedisTests : IAsyncLifetime
    {
        private const string Tenant = "TENANTA";
        private static readonly string LoginKey = Guid.NewGuid().ToString("N");
        private static readonly InboxItem Item = new("notify", "{}", "action.k1.notify", "evt-1");
        private readonly RedisContainer _redis = new RedisBuilder("redis:7.4-alpine").Build();
        private ConnectionMultiplexer? _admin;

        public async Task InitializeAsync()
        {
            await _redis.StartAsync();
            _admin = await ConnectionMultiplexer.ConnectAsync(_redis.GetConnectionString() + ",allowAdmin=true");
            var server = _admin.GetServers()[0];
            // Today's writer login: may only add to the tenant streams (plus what the client needs to connect).
            await server.ExecuteAsync("ACL", "SETUSER", "xadd-only", "on", ">" + LoginKey, "resetkeys", "~fn:*", "-@all", "+@connection", "+info", "+xadd");
            // The asked change (docs/devops-handoff.md): also XLEN on the inbox and SET/DEL on the write-once markers.
            await server.ExecuteAsync("ACL", "SETUSER", "writer", "on", ">" + LoginKey, "resetkeys", "~fn:*", "-@all", "+@connection", "+info", "+xadd", "+xlen", "+set", "+del");
        }

        public async Task DisposeAsync()
        {
            _admin?.Dispose();
            await _redis.DisposeAsync();
        }

        private TenantInboxWriter Writer(string user)
        {
            var options = ConfigurationOptions.Parse(_redis.GetConnectionString());
            options.User = user;
            options.Password = LoginKey;
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [TenantRedis.WriterConnectionKey] = options.ToString(includePassword: true) })
                .Build();
            return new TenantInboxWriter(new TenantRedis(configuration), NullLogger<TenantInboxWriter>.Instance);
        }

        [Fact]
        public async Task TodaysXaddOnlyLogin_StillWrites_WithoutCapOrMarker()
        {
            var writer = Writer("xadd-only");

            (await writer.HasRoomAsync(Tenant)).Should().BeTrue();
            (await writer.ClaimAsync(Tenant, Item.IdempotencyKey)).Should().BeTrue();
            (await writer.ClaimAsync(Tenant, Item.IdempotencyKey)).Should().BeTrue("without SET there is no marker; the pods still dedupe");
            await writer.WriteAsync(Tenant, Item);

            (await _admin!.GetDatabase().StreamLengthAsync(FunctionAppConstants.InboxStream(Tenant))).Should().Be(1);
        }

        [Fact]
        public async Task TheItemsGrant_GoesUnderTheGenesisName_WithNoSignature()
        {
            const string grant = "dg_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            await Writer("xadd-only").WriteAsync(Tenant, Item with { Grant = grant });

            var entry = (await _admin!.GetDatabase().StreamRangeAsync(FunctionAppConstants.InboxStream(Tenant))).Single();
            entry.Values.Should().Contain(v => v.Name == "DelegationGrant" && v.Value == grant);
            entry.Values.Select(v => v.Name.ToString()).Should().NotContain(["grant", "senderSig"]);
        }

        [Fact]
        public async Task WithTheAclChange_EachKeyIsClaimedOnce_AndReleasedAfterAFailure()
        {
            var writer = Writer("writer");

            (await writer.ClaimAsync(Tenant, Item.IdempotencyKey)).Should().BeTrue();
            (await writer.ClaimAsync(Tenant, Item.IdempotencyKey)).Should().BeFalse("the second delivery of the same key");
            await writer.ReleaseAsync(Tenant, Item.IdempotencyKey);
            (await writer.ClaimAsync(Tenant, Item.IdempotencyKey)).Should().BeTrue("a released marker can be taken again");

            var ttl = await _admin!.GetDatabase().KeyTimeToLiveAsync(FunctionAppConstants.InboxOnceKey(Tenant, Item.IdempotencyKey));
            ttl.Should().NotBeNull().And.BeLessThanOrEqualTo(FunctionAppConstants.InboxOnceTtl);
        }

        [Fact]
        public async Task WithTheAclChange_AFullInbox_HasNoRoom()
        {
            var writer = Writer("writer");
            var db = _admin!.GetDatabase();
            var stream = FunctionAppConstants.InboxStream(Tenant);
            await writer.WriteAsync(Tenant, Item);
            (await writer.HasRoomAsync(Tenant)).Should().BeTrue();

            var batch = db.CreateBatch();
            var adds = Enumerable.Range(1, (int)FunctionAppConstants.InboxMaxLength - 1)
                .Select(_ => batch.StreamAddAsync(stream, "type", "action"))
                .ToList();
            batch.Execute();
            await Task.WhenAll(adds);

            (await writer.HasRoomAsync(Tenant)).Should().BeFalse();
        }
    }
}
