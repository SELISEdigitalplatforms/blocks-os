using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Mail.DomainService.Mails;
using Mail.DomainService.MailboxSync;
using Mail.DomainService.Mails.Strategies;
using Mail.DomainService.Ses;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Workers.Tests.MailBoxSyncHost;

/// <summary>
/// Design §9.2, with the controller's ruling of 2026-11-17 (parity with the old service: dedup per tenant): partial
/// unique index <c>{MessageId: 1}</c> where <c>IsInbound: true</c> on each tenant's <c>MailBoxEntitys</c>. It is created on production data the old MailBoxSyncService still writes,
/// so creation is additive: no existing row is ever deleted or changed, a tenant whose rows already break it gets one
/// Warning and is synced without it, and SES outgoing rows (same MessageId, no configuration, not inbound) still
/// insert. Real Mongo (EphemeralMongo).
/// </summary>
[Collection(MailBoxSyncRedisCollection.Name)]
public sealed class InboundMailIndexTests(MailBoxSyncRedisFixture redis) : IDisposable
{
    private readonly MailboxSyncMongo _mongo = new();

    public void Dispose() => _mongo.Dispose();

    private static BsonDocument InboundRow(string messageId, string configId) => new()
    {
        { "_id", Guid.NewGuid().ToString() },
        { "MessageId", messageId },
        { "MailServerConfigurationId", configId },
        { "Subject", "s" },
        { "Status", "Received" },
        { "IsInbound", true },
    };

    private static BsonDocument SesRow(string messageId, string status) => new()
    {
        { "_id", Guid.NewGuid().ToString() },
        { "MessageId", messageId },
        { "MailServerConfigurationId", "" },
        { "Status", status },
        { "IsInbound", false },
    };

    private IMongoCollection<BsonDocument> Raw(string tenant) => _mongo.Tenant(tenant).GetCollection<BsonDocument>("MailBoxEntitys");

    private List<BsonDocument> Snapshot(string tenant) => Raw(tenant).Find(FilterDefinition<BsonDocument>.Empty).Sort("{ _id: 1 }").ToList();

    private BsonDocument? IndexSpec(string tenant) =>
        Raw(tenant).Indexes.List().ToList().SingleOrDefault(i => i["name"] == InboundMailIndex.Name);

    private MailBoxSyncService SyncService(IMailBoxSyncRepository repository, Mock<IMessageClient> messages) =>
        new(repository, messages.Object, Mock.Of<IImapClientFactory>(), Logic.TestSupport.MailSecretsTestDoubles.PasswordResolver());

    [Fact]
    public async Task Creates_the_partial_unique_index_without_touching_existing_rows()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        await Raw(tenant).InsertManyAsync(
        [
            InboundRow("a@x", "c1"), InboundRow("b@x", "c2"), InboundRow("c@x", "c1"),
            // SES status rows for one sent mail: same MessageId, no configuration, not inbound.
            SesRow("a@x", "Sent"), SesRow("a@x", "Delivered"),
            new BsonDocument { { "_id", Guid.NewGuid().ToString() }, { "MessageId", "a@x" }, { "IsInbound", false } },
        ]);
        var before = Snapshot(tenant);

        var state = await _mongo.Index().EnsureAsync(tenant, CancellationToken.None);

        state.Should().Be(InboundMailIndexState.Present);
        var spec = IndexSpec(tenant);
        spec.Should().NotBeNull();
        spec!["key"].Should().Be(new BsonDocument("MessageId", 1));
        spec["unique"].AsBoolean.Should().BeTrue();
        spec["partialFilterExpression"].Should().Be(new BsonDocument("IsInbound", true));
        Snapshot(tenant).Should().Equal(before, "creating the index changes no row");
    }

    [Fact]
    public async Task The_same_index_under_another_name_is_left_alone_with_one_warning()
    {
        // Someone created the same index by hand under another name: MongoDB refuses a second copy of it. That index
        // is kept as it is and the tenant syncs; the worker never drops or replaces an index.
        var tenant = MailboxSyncMongo.NewTenantId();
        await Raw(tenant).Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
            new BsonDocument("MessageId", 1),
            new CreateIndexOptions<BsonDocument>
            {
                Name = "by_hand",
                Unique = true,
                PartialFilterExpression = new BsonDocument("IsInbound", true),
            }));
        var logger = new RecordingLogger<InboundMailIndex>();
        var index = _mongo.Index(logger);

        (await index.EnsureAsync(tenant, CancellationToken.None)).Should().Be(InboundMailIndexState.SkippedConflict);
        (await index.EnsureAsync(tenant, CancellationToken.None)).Should().Be(InboundMailIndexState.SkippedConflict);

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(tenant, StringComparison.Ordinal));
        var names = (await Raw(tenant).Indexes.List().ToListAsync()).Select(i => i["name"].AsString);
        names.Should().BeEquivalentTo(["_id_", "by_hand"]);
    }

    [Fact]
    public async Task Two_replicas_creating_the_index_at_once_both_succeed()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        await Raw(tenant).InsertOneAsync(InboundRow("a@x", "c1"));

        var states = await Task.WhenAll(
            _mongo.Index().EnsureAsync(tenant, CancellationToken.None),
            _mongo.Index().EnsureAsync(tenant, CancellationToken.None));

        states.Should().OnlyContain(s => s == InboundMailIndexState.Present);
        IndexSpec(tenant).Should().NotBeNull();
    }

    [Fact]
    public async Task A_tenant_with_existing_duplicates_logs_one_warning_and_syncs_without_the_index()
    {
        var dirty = MailboxSyncMongo.NewTenantId();
        var clean = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(dirty, MailboxSyncMongo.Inbound("c1"));
        _mongo.AddTenant(clean, MailboxSyncMongo.Inbound("c1"));
        await Raw(dirty).InsertManyAsync([InboundRow("dup@x", "c1"), InboundRow("dup@x", "c1"), InboundRow("ok@x", "c1"), SesRow("dup@x", "Sent")]);
        var before = Snapshot(dirty);

        var logger = new RecordingLogger<InboundMailIndex>();
        var index = _mongo.Index(logger);
        var inbound = new RecordingInboundPoller((_, _, _) => Task.CompletedTask);
        await using var replica = await RedisReplica.ConnectAsync(redis.ConnectionString);
        var poller = new MailBoxSyncPoller(_mongo.Repository(), new InboundMailPollerRegistry([inbound]), replica.Lock, index,
            NullLogger<MailBoxSyncPoller>.Instance, MailBoxSyncTestData.Config());

        for (var pass = 0; pass < 3; pass++)
        {
            await poller.SyncAllTenantsAsync(CancellationToken.None);
        }

        List<(LogLevel Level, string Message, Exception? Exception)> warnings;
        lock (logger.Entries)
        {
            warnings = logger.Entries.Where(e => e.Level >= LogLevel.Warning).ToList();
        }

        warnings.Should().ContainSingle("one Warning per tenant, not one per pass");
        warnings[0].Level.Should().Be(LogLevel.Warning);
        warnings[0].Message.Should().Contain(dirty);
        IndexSpec(dirty).Should().BeNull("the index is skipped in a tenant whose rows already break it");
        Snapshot(dirty).Should().Equal(before, "existing rows are never deleted or changed");
        inbound.Completed(dirty, "c1").Should().Be(3, "the tenant is still synced on every pass");
        IndexSpec(clean).Should().NotBeNull("other tenants still get the index");
        inbound.Completed(clean, "c1").Should().Be(3);
    }

    [Fact]
    public async Task Sync_without_the_index_still_stores_a_message_once_per_tenant()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        await Raw(tenant).InsertManyAsync([InboundRow("dup@x", "c1"), InboundRow("dup@x", "c1")]);
        (await _mongo.Index().EnsureAsync(tenant, CancellationToken.None)).Should().Be(InboundMailIndexState.SkippedDuplicates);
        var messages = new Mock<IMessageClient>();
        var service = SyncService(_mongo.Repository(), messages);

        (await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c1"), tenant, MailBoxSyncTestData.Message("new@x"))).Should().BeTrue();
        (await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c1"), tenant, MailBoxSyncTestData.Message("new@x"))).Should().BeFalse();

        (await _mongo.Mails(tenant).CountDocumentsAsync(m => m.MessageId == "new@x")).Should().Be(1);
    }

    [Fact]
    public async Task A_tenant_with_no_index_at_all_still_stores_a_message_once_across_two_mailboxes()
    {
        // EnsureAsync is never called: the dedup comes from the "already stored?" check alone, not from the index.
        var tenant = MailboxSyncMongo.NewTenantId();
        var messages = new Mock<IMessageClient>();
        var service = SyncService(_mongo.Repository(), messages);
        var mail = MailBoxSyncTestData.Message("noindex@x");

        (await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c1"), tenant, mail)).Should().BeTrue();
        (await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c2"), tenant, mail)).Should().BeFalse();

        IndexSpec(tenant).Should().BeNull("no index was ever created in this tenant");
        (await _mongo.Mails(tenant).CountDocumentsAsync(m => m.MessageId == "noindex@x")).Should().Be(1);
        messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<EmailTriggerEvent>>()), Times.Once);
    }

    [Fact]
    public async Task An_outgoing_SES_row_with_the_same_MessageId_counts_as_stored_so_the_inbound_mail_is_not_added()
    {
        // The old service's "already stored?" check ignored IsInbound, so an SES status row hides an inbound mail of
        // the same MessageId. Kept as is: no new row and no trigger.
        var tenant = MailboxSyncMongo.NewTenantId();
        await Raw(tenant).InsertOneAsync(SesRow("ses@x", "Sent"));
        var before = Snapshot(tenant);
        var messages = new Mock<IMessageClient>();
        var service = SyncService(_mongo.Repository(), messages);

        (await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c1"), tenant, MailBoxSyncTestData.Message("ses@x"))).Should().BeFalse();

        Snapshot(tenant).Should().Equal(before, "no new row");
        messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<EmailTriggerEvent>>()), Times.Never);
    }

    [Fact]
    public async Task A_failed_index_build_with_a_permission_error_logs_one_warning_across_two_passes()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(tenant, MailboxSyncMongo.Inbound("c1"));
        var indexes = new Mock<IMongoIndexManager<MailBoxEntity>>();
        indexes.Setup(i => i.CreateOneAsync(It.IsAny<CreateIndexModel<MailBoxEntity>>(), It.IsAny<CreateOneIndexOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new MongoCommandException(
                new MongoDB.Driver.Core.Connections.ConnectionId(new MongoDB.Driver.Core.Servers.ServerId(
                    new MongoDB.Driver.Core.Clusters.ClusterId(1), new System.Net.DnsEndPoint("localhost", 27017))),
                "not authorized on db to execute command createIndexes",
                new BsonDocument("createIndexes", "MailBoxEntitys"),
                new BsonDocument { { "ok", 0 }, { "code", 13 }, { "codeName", "Unauthorized" } }));
        var collection = new Mock<IMongoCollection<MailBoxEntity>>();
        collection.SetupGet(c => c.Indexes).Returns(indexes.Object);
        var database = new Mock<IMongoDatabase>();
        database.Setup(d => d.GetCollection<MailBoxEntity>("MailBoxEntitys", It.IsAny<MongoCollectionSettings>())).Returns(collection.Object);
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase(tenant)).Returns(database.Object);

        var indexLogger = new RecordingLogger<InboundMailIndex>();
        var pollerLogger = new RecordingLogger<MailBoxSyncPoller>();
        var index = new InboundMailIndex(provider.Object, indexLogger);
        var inbound = new RecordingInboundPoller((_, _, _) => Task.CompletedTask);
        await using var replica = await RedisReplica.ConnectAsync(redis.ConnectionString);
        var poller = new MailBoxSyncPoller(_mongo.Repository(), new InboundMailPollerRegistry([inbound]), replica.Lock, index,
            pollerLogger, MailBoxSyncTestData.Config());

        await poller.SyncAllTenantsAsync(CancellationToken.None);
        await poller.SyncAllTenantsAsync(CancellationToken.None);

        int Warnings<T>(RecordingLogger<T> l)
        {
            lock (l.Entries)
            {
                return l.Entries.Count(e => e.Level >= LogLevel.Warning && e.Message.Contains(tenant));
            }
        }

        (Warnings(indexLogger) + Warnings(pollerLogger)).Should().Be(1, "one Warning per tenant per process, not one per pass");
        inbound.Completed(tenant, "c1").Should().Be(2, "the tenant is still synced on both passes");
        provider.Verify(p => p.GetDatabase(tenant), Times.Once, "a skipped tenant is not retried within the process");
    }

    [Fact]
    public async Task The_same_message_in_two_mailboxes_of_one_tenant_is_stored_once_and_fires_one_trigger()
    {
        // As the old MailBoxSyncService: "already stored?" is asked of the whole tenant, whichever mailbox the mail
        // arrives in.
        var tenant = MailboxSyncMongo.NewTenantId();
        (await _mongo.Index().EnsureAsync(tenant, CancellationToken.None)).Should().Be(InboundMailIndexState.Present);
        var messages = new Mock<IMessageClient>();
        var service = SyncService(_mongo.Repository(), messages);
        var mail = MailBoxSyncTestData.Message("shared@x");

        (await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c1"), tenant, mail)).Should().BeTrue();
        (await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c2"), tenant, mail)).Should().BeFalse();
        (await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c1"), tenant, mail)).Should().BeFalse();

        var stored = await _mongo.Mails(tenant).Find(m => m.MessageId == "shared@x").ToListAsync();
        stored.Should().ContainSingle().Which.MailServerConfigurationId.Should().Be("c1");
        messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<EmailTriggerEvent>>()), Times.Once);
    }

    [Fact]
    public async Task A_message_stored_before_switch_over_is_not_stored_again_by_either_mailbox()
    {
        // Written by the old MailBoxSyncService (its shape, its plain insert) before the new worker started.
        var tenant = MailboxSyncMongo.NewTenantId();
        await Raw(tenant).InsertOneAsync(new BsonDocument
        {
            { "_id", Guid.NewGuid().ToString() },
            { "MessageId", "old@x" },
            { "MailServerConfigurationId", "c1" },
            { "Subject", "old" },
            { "Status", "Received" },
            { "Date", DateTime.UtcNow.AddDays(-30) },
            { "RawMime", "raw" },
            { "IsInbound", true },
        });
        var before = Snapshot(tenant);
        (await _mongo.Index().EnsureAsync(tenant, CancellationToken.None)).Should().Be(InboundMailIndexState.Present);
        var messages = new Mock<IMessageClient>();
        var service = SyncService(_mongo.Repository(), messages);
        var mail = MailBoxSyncTestData.Message("old@x");

        (await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c1"), tenant, mail)).Should().BeFalse();
        (await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c2"), tenant, mail)).Should().BeFalse();

        Snapshot(tenant).Should().Equal(before, "nothing is stored again and the old row is unchanged");
        messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<EmailTriggerEvent>>()), Times.Never,
            "no workflow starts for old mail");
    }

    [Fact]
    public async Task A_duplicate_insert_race_in_one_tenant_is_caught_and_ignored()
    {
        // Both stores pass the "already stored?" check before either inserts (as when a lock is lost mid-message or
        // the old service runs alongside): the index refuses the second insert, which is caught and ignored.
        var tenant = MailboxSyncMongo.NewTenantId();
        (await _mongo.Index().EnsureAsync(tenant, CancellationToken.None)).Should().Be(InboundMailIndexState.Present);
        var repository = new BarrierAfterExists(_mongo.Repository(), parties: 2);
        var messages = new Mock<IMessageClient>();
        var service = SyncService(repository, messages);

        var results = await Task.WhenAll(
            Task.Run(() => service.StoreInboundAsync(MailboxSyncMongo.Inbound("c1"), tenant, MailBoxSyncTestData.Message("race@x"))),
            Task.Run(() => service.StoreInboundAsync(MailboxSyncMongo.Inbound("c2"), tenant, MailBoxSyncTestData.Message("race@x"))));

        results.Should().BeEquivalentTo([true, false]);
        (await _mongo.Mails(tenant).CountDocumentsAsync(m => m.MessageId == "race@x")).Should().Be(1);
        messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<EmailTriggerEvent>>()), Times.Once,
            "the mail's trigger is published once");
    }

    [Fact]
    public async Task Ses_outgoing_status_rows_with_the_same_message_id_still_insert()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        (await _mongo.Index().EnsureAsync(tenant, CancellationToken.None)).Should().Be(InboundMailIndexState.Present);
        var service = SyncService(_mongo.Repository(), new Mock<IMessageClient>());
        await service.StoreInboundAsync(MailboxSyncMongo.Inbound("c1"), tenant, MailBoxSyncTestData.Message("out@x"));

        static SesEventNotification Event(string type) => new()
        {
            EventType = type,
            Mail = new SesMail { MessageId = "out@x", Source = "me@x", Destination = ["a@y", "b@y"], Headers = [], Timestamp = DateTime.UtcNow },
        };

        await service.SyncOutgoingAsync(Event("Send"), tenant);
        await service.SyncOutgoingAsync(Event("Delivery"), tenant);
        await service.SyncOutgoingAsync(Event("Delivery"), tenant);
        // A row with no configuration field at all (written by an older build) is not inbound either.
        await Raw(tenant).InsertOneAsync(new BsonDocument { { "_id", Guid.NewGuid().ToString() }, { "MessageId", "out@x" }, { "IsInbound", false } });
        await Raw(tenant).InsertOneAsync(new BsonDocument { { "_id", Guid.NewGuid().ToString() }, { "MessageId", "out@x" }, { "IsInbound", false } });

        (await _mongo.Mails(tenant).CountDocumentsAsync(m => m.MessageId == "out@x" && !m.IsInbound)).Should().Be(8);
        (await _mongo.Mails(tenant).CountDocumentsAsync(m => m.MessageId == "out@x" && m.IsInbound)).Should().Be(1);
    }

    [Fact]
    public async Task An_old_service_style_duplicate_insert_is_refused_and_the_stored_row_is_unchanged()
    {
        // While the old MailBoxSyncService still runs it inserts with a plain InsertOne after a tenant-wide
        // "already stored?" check. With the index in place, the only way it inserts a second copy for one mailbox is
        // a race with the new worker, and that insert now fails with a duplicate-key error (it logs it and the next
        // poll sees the row). Nothing already stored is overwritten.
        var tenant = MailboxSyncMongo.NewTenantId();
        (await _mongo.Index().EnsureAsync(tenant, CancellationToken.None)).Should().Be(InboundMailIndexState.Present);
        var repository = _mongo.Repository();
        await repository.InsertAsync(new MailBoxEntity { ItemId = "first", MessageId = "m@x", MailServerConfigurationId = "c1", Subject = "first", IsInbound = true }, tenant);
        var before = Snapshot(tenant);

        var act = () => repository.InsertAsync(new MailBoxEntity { ItemId = "second", MessageId = "m@x", MailServerConfigurationId = "c2", Subject = "second", IsInbound = true }, tenant);

        (await act.Should().ThrowAsync<MongoWriteException>()).Which.WriteError.Category.Should().Be(ServerErrorCategory.DuplicateKey);
        Snapshot(tenant).Should().Equal(before);
    }

    [Fact]
    public async Task A_tenant_without_inbound_mailboxes_gets_no_collection_or_index()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(tenant);
        await using var replica = await RedisReplica.ConnectAsync(redis.ConnectionString);
        var poller = new MailBoxSyncPoller(_mongo.Repository(),
            new InboundMailPollerRegistry([new RecordingInboundPoller((_, _, _) => Task.CompletedTask)]), replica.Lock, _mongo.Index(),
            NullLogger<MailBoxSyncPoller>.Instance, MailBoxSyncTestData.Config());

        await poller.SyncAllTenantsAsync(CancellationToken.None);

        (await _mongo.Tenant(tenant).ListCollectionNames().ToListAsync()).Should().NotContain("MailBoxEntitys");
    }

    /// <summary>The real repository, with every caller held after its "already stored?" check until all have made it.</summary>
    private sealed class BarrierAfterExists(IMailBoxSyncRepository inner, int parties) : IMailBoxSyncRepository
    {
        private readonly Barrier _barrier = new(parties);

        public async Task<bool> ExistsAsync(string messageId, string tenantId)
        {
            var exists = await inner.ExistsAsync(messageId, tenantId);
            _barrier.SignalAndWait(TimeSpan.FromSeconds(10)).Should().BeTrue();
            return exists;
        }

        public Task InsertAsync(MailBoxEntity mail, string tenantId) => inner.InsertAsync(mail, tenantId);

        public Task<List<Tenant>> GetTenantsAsync() => inner.GetTenantsAsync();

        public Task<List<Mail.DomainService.Entities.MailServerConfiguration>> GetImapConfigurationsAsync(Tenant tenant) =>
            inner.GetImapConfigurationsAsync(tenant);

        public Task<MailBoxSyncCursor?> GetSyncCursorAsync(string configurationId, string tenantId) =>
            inner.GetSyncCursorAsync(configurationId, tenantId);

        public Task SaveSyncCursorAsync(MailBoxSyncCursor cursor, string tenantId) => inner.SaveSyncCursorAsync(cursor, tenantId);
    }
}
