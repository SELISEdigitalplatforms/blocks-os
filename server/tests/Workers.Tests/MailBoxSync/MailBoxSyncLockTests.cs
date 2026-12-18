using System.Diagnostics;
using Blocks.Distributed;
using Blocks.Genesis;
using FluentAssertions;
using Mail.DomainService.MailboxSync;
using Mail.DomainService.Mails.Strategies;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MongoDB.Driver;
using StackExchange.Redis;

namespace Workers.Tests.MailBoxSyncHost;

/// <summary>
/// Design §9.2: one Redis lock per mailbox (<c>mailboxsync:{tenantId}:{configId}</c>, ttl 5 min, extended every
/// minute), so MailBoxSync.Worker replicas never sync one mailbox at once; a pass whose lock cannot be extended stops.
/// Real Redis (Testcontainers) and real Mongo (EphemeralMongo); each replica has its own Redis connection.
/// Safety is asserted strictly, liveness loosely (CI has 2 vCPU).
/// </summary>
[Collection(MailBoxSyncRedisCollection.Name)]
public sealed class MailBoxSyncLockTests(MailBoxSyncRedisFixture redis) : IDisposable
{
    private readonly MailboxSyncMongo _mongo = new();

    public void Dispose() => _mongo.Dispose();

    private MailBoxSyncPoller Poller(
        IInboundMailPoller inbound, IDistributedLock distributedLock, IConfiguration? configuration = null, ILogger<MailBoxSyncPoller>? logger = null) =>
        new(_mongo.Repository(), new InboundMailPollerRegistry([inbound]), distributedLock, _mongo.Index(),
            logger ?? NullLogger<MailBoxSyncPoller>.Instance, configuration ?? MailBoxSyncTestData.Config());

    private static async Task LoopPassesAsync(MailBoxSyncPoller poller, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await poller.SyncAllTenantsAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
        }
    }

    [Fact]
    public void Lock_key_ttl_and_extend_interval_are_the_designed_ones()
    {
        MailBoxSyncPoller.LockKey("tenant-1", "config-1").Should().Be("mailboxsync:tenant-1:config-1");

        var poller = Poller(new RecordingInboundPoller((_, _, _) => Task.CompletedTask), Mock.Of<IDistributedLock>(),
            MailBoxSyncTestData.DefaultConfig());

        poller.LockTtl.Should().Be(TimeSpan.FromMinutes(5));
        poller.LockExtendInterval.Should().Be(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_pass_holds_the_mailbox_lock_in_redis_with_a_five_minute_ttl()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(tenant, MailboxSyncMongo.Inbound("c1"));
        var release = new TaskCompletionSource();
        var inbound = new RecordingInboundPoller((_, _, ct) => release.Task.WaitAsync(ct));
        await using var replica = await RedisReplica.ConnectAsync(redis.ConnectionString);
        var poller = Poller(inbound, replica.Lock, MailBoxSyncTestData.DefaultConfig());

        var pass = poller.SyncAllTenantsAsync(CancellationToken.None);
        (await MailBoxSyncTestData.UntilAsync(() => inbound.Active(tenant, "c1") == 1, TimeSpan.FromSeconds(10))).Should().BeTrue();

        var ttl = await replica.Database.KeyTimeToLiveAsync(RedisReplica.RedisKey(tenant, "c1"));
        release.SetResult();
        await pass.WaitAsync(TimeSpan.FromSeconds(10));

        ttl.Should().NotBeNull("the pass runs under the lock");
        ttl!.Value.Should().BeGreaterThan(TimeSpan.FromMinutes(4)).And.BeLessThanOrEqualTo(TimeSpan.FromMinutes(5));
        (await replica.Database.KeyExistsAsync(RedisReplica.RedisKey(tenant, "c1"))).Should().BeFalse("the lock is released after the pass");
    }

    [Fact]
    public async Task Two_pollers_never_sync_one_mailbox_at_once()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(tenant, MailboxSyncMongo.Inbound("c1"), MailboxSyncMongo.Inbound("c2"), MailboxSyncMongo.Inbound("c3"));
        // One poll recorder shared by both replicas: it sees every poll of a mailbox, whichever replica runs it.
        var inbound = new RecordingInboundPoller((_, _, ct) => Task.Delay(300, ct));
        await using var a = await RedisReplica.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisReplica.ConnectAsync(redis.ConnectionString);
        var first = Poller(inbound, a.Lock);
        var second = Poller(inbound, b.Lock);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await Task.WhenAll(LoopPassesAsync(first, stop.Token), LoopPassesAsync(second, stop.Token));

        inbound.MaxActive.Should().HaveCount(3);
        inbound.MaxActive.Values.Should().OnlyContain(n => n == 1, "two replicas never poll one mailbox at once");
        foreach (var config in new[] { "c1", "c2", "c3" })
        {
            inbound.Completed(tenant, config).Should().BeGreaterThan(0, $"{config} is still synced");
        }
    }

    [Fact]
    public async Task A_pass_longer_than_the_ttl_keeps_its_lock()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(tenant, MailboxSyncMongo.Inbound("c1"));
        // A ttl well above the extend interval: a CI runner can stall for seconds, and a stall longer than ttl minus
        // extend rightly loses the lock. The pass still outlives the ttl, so only extending keeps the other replica out.
        var config = MailBoxSyncTestData.Config(lockTtlSeconds: 12, lockExtendSeconds: 1);
        var longPass = TimeSpan.FromSeconds(16);
        var holder = new RecordingInboundPoller((_, _, ct) => Task.Delay(longPass, ct));
        // The contender records, at the moment it starts, whether the long pass is still running. Checking its start
        // count after the loop instead races: the long pass can end and release the lock between the loop's
        // IsCompleted check and the contender's next pass, which then rightly takes the free mailbox.
        var startsWhileHeld = 0;
        var contender = new RecordingInboundPoller((_, _, _) =>
        {
            if (holder.Active(tenant, "c1") > 0)
            {
                Interlocked.Increment(ref startsWhileHeld);
            }

            return Task.CompletedTask;
        });
        await using var a = await RedisReplica.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisReplica.ConnectAsync(redis.ConnectionString);

        var holding = Poller(holder, a.Lock, config).SyncAllTenantsAsync(CancellationToken.None);
        (await MailBoxSyncTestData.UntilAsync(() => holder.Active(tenant, "c1") == 1, TimeSpan.FromSeconds(10))).Should().BeTrue();

        var contending = Poller(contender, b.Lock, config);
        var ttlSamples = new List<TimeSpan?>();
        while (!holding.IsCompleted)
        {
            await contending.SyncAllTenantsAsync(CancellationToken.None);
            if (holder.Active(tenant, "c1") == 1)
            {
                ttlSamples.Add(await a.Database.KeyTimeToLiveAsync(RedisReplica.RedisKey(tenant, "c1")));
            }

            await Task.Delay(200);
        }

        await holding;
        holder.Completed(tenant, "c1").Should().Be(1, "the long pass ran to its end");
        holder.Cancelled(tenant, "c1").Should().Be(0);
        ttlSamples.Should().HaveCountGreaterThan(10).And.OnlyContain(t => t.HasValue && t.Value > TimeSpan.Zero);
        Volatile.Read(ref startsWhileHeld).Should().Be(0, "the other replica never gets the mailbox while the long pass holds it");

        // Liveness (loose): once the pass is over the other replica gets the mailbox.
        await contending.SyncAllTenantsAsync(CancellationToken.None);
        contender.Completed(tenant, "c1").Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task A_failed_extend_stops_the_pass_for_that_mailbox_and_the_next_mailbox_still_syncs()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(tenant, MailboxSyncMongo.Inbound("c1"), MailboxSyncMongo.Inbound("c2"));
        var inbound = new RecordingInboundPoller((config, _, ct) =>
            config.ItemId == "c1" ? Task.Delay(Timeout.InfiniteTimeSpan, ct) : Task.CompletedTask);
        var logger = new RecordingLogger<MailBoxSyncPoller>();
        await using var replica = await RedisReplica.ConnectAsync(redis.ConnectionString);
        var poller = Poller(inbound, replica.Lock, logger: logger);

        var pass = poller.SyncAllTenantsAsync(CancellationToken.None);
        (await MailBoxSyncTestData.UntilAsync(() => inbound.Active(tenant, "c1") == 1, TimeSpan.FromSeconds(10))).Should().BeTrue();

        // Another owner now holds the key (as after an expiry and a take by another replica): the owner-checked
        // extend fails.
        var key = RedisReplica.RedisKey(tenant, "c1");
        await replica.Database.StringSetAsync(key, "another-replica", TimeSpan.FromSeconds(30));
        var clock = Stopwatch.StartNew();

        await pass.WaitAsync(TimeSpan.FromSeconds(10));

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4), "the next extend (every second here) fails and stops the pass");
        inbound.Cancelled(tenant, "c1").Should().Be(1);
        inbound.Completed(tenant, "c2").Should().Be(1, "the other mailbox of the tenant still syncs");
        ((string?)await replica.Database.StringGetAsync(key)).Should().Be("another-replica", "a lost lock is never released or extended");
        lock (logger.Entries)
        {
            logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("c1", StringComparison.Ordinal)
                                                 && e.Message.Contains(tenant, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_failed_extend_stops_an_imap_pass_between_messages()
    {
        // The real IMAP path: LegacyImapPoller -> MailBoxSyncService -> MailBoxSyncRepository on Mongo.
        var tenant = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(tenant, MailboxSyncMongo.Inbound("c1"));
        var messages = Enumerable.Range(0, 40).Select(i => MailBoxSyncTestData.Message($"m{i}@example.com")).ToList();
        var imap = new SlowImapClientFactory(messages, TimeSpan.FromMilliseconds(200));
        var sync = new MailBoxSyncService(_mongo.Repository(), Mock.Of<IMessageClient>(), imap, Logic.TestSupport.MailSecretsTestDoubles.PasswordResolver());
        await using var replica = await RedisReplica.ConnectAsync(redis.ConnectionString);
        var poller = Poller(new ZohoImapPoller(sync), replica.Lock);

        var pass = poller.SyncAllTenantsAsync(CancellationToken.None);
        (await MailBoxSyncTestData.UntilAsync(() => _mongo.Mails(tenant).CountDocuments(m => true) >= 3, TimeSpan.FromSeconds(10))).Should().BeTrue();
        await replica.Database.StringSetAsync(RedisReplica.RedisKey(tenant, "c1"), "another-replica", TimeSpan.FromSeconds(30));
        await pass.WaitAsync(TimeSpan.FromSeconds(10));

        var storedAtStop = _mongo.Mails(tenant).CountDocuments(m => true);
        await Task.Delay(1000);

        storedAtStop.Should().BeLessThan(messages.Count, "the pass stopped part way through the inbox");
        _mongo.Mails(tenant).CountDocuments(m => true).Should().Be(storedAtStop, "nothing is stored after the pass stopped");
    }
}
