using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Mail.DomainService.MailboxSync;
using Mail.DomainService.Mails.Recording;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Mail.DomainService.Tests.Recording
{
    /// <summary>
    /// Story #373 Phase 2 §6.3: the non-unique <c>MailId_1</c> and <c>MessageId_1</c> indexes, ensured once per tenant
    /// per process in the background. Additive only; refusals are remembered and logged once, timeouts are not.
    /// </summary>
    public sealed class MailAttemptIndexTests : IDisposable
    {
        private readonly MailAttemptMongo _mongo = new();
        private readonly LevelLogger<MailAttemptIndex> _log = new();

        public void Dispose() => _mongo.Dispose();

        private static CreateIndexModel<MailBoxEntity> AnyModel => It.IsAny<CreateIndexModel<MailBoxEntity>>();

        private static void Wait(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException("The background ensure did not finish.");
                }

                Thread.Sleep(20);
            }
        }

        [Fact]
        public async Task Creates_both_indexes_without_touching_rows()
        {
            // H16 on a real MongoDB: both non-unique indexes, nothing else changed.
            var tenant = MailAttemptMongo.NewTenantId();
            await _mongo.Raw(tenant).InsertOneAsync(new BsonDocument { { "_id", "r1" }, { "MessageId", "m1" }, { "Status", "Sent" } });

            var state = await new MailAttemptIndex(_mongo.Provider, _log).EnsureAsync(tenant, CancellationToken.None);

            state.Should().Be(MailAttemptIndexState.Present);
            var indexes = (await _mongo.Raw(tenant).Indexes.ListAsync()).ToList();
            indexes.Should().ContainSingle(i => i["name"] == MailAttemptIndex.MailIdIndexName)
                .Which["key"].Should().Be(new BsonDocument("MailId", 1));
            var messageId = indexes.Should().ContainSingle(i => i["name"] == MailAttemptIndex.MessageIdIndexName).Subject;
            messageId["key"].Should().Be(new BsonDocument("MessageId", 1));
            messageId.Contains("unique").Should().BeFalse();
            (await _mongo.Raw(tenant).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(1);
            _log.Entries.Should().BeEmpty();
        }

        [Fact]
        public async Task The_inbound_unique_index_first_then_this_ensure_keeps_both()
        {
            // C18, C9: same key as MessageId_1_inbound_unique, other name and options.
            var tenant = MailAttemptMongo.NewTenantId();
            var inbound = await new InboundMailIndex(_mongo.Provider, NullLogger<InboundMailIndex>.Instance).EnsureAsync(tenant, CancellationToken.None);
            inbound.Should().Be(InboundMailIndexState.Present);

            var state = await new MailAttemptIndex(_mongo.Provider, _log).EnsureAsync(tenant, CancellationToken.None);

            state.Should().Be(MailAttemptIndexState.Present);
            _mongo.IndexNames(tenant).Should().Contain([InboundMailIndex.Name, MailAttemptIndex.MessageIdIndexName, MailAttemptIndex.MailIdIndexName]);
        }

        [Fact]
        public async Task This_ensure_first_then_the_inbound_unique_index_is_still_created()
        {
            // C9: the inbound sync's index is unaffected whichever process runs first.
            var tenant = MailAttemptMongo.NewTenantId();
            await new MailAttemptIndex(_mongo.Provider, _log).EnsureAsync(tenant, CancellationToken.None);

            var inbound = await new InboundMailIndex(_mongo.Provider, NullLogger<InboundMailIndex>.Instance).EnsureAsync(tenant, CancellationToken.None);

            inbound.Should().Be(InboundMailIndexState.Present);
            _mongo.IndexNames(tenant).Should().Contain([InboundMailIndex.Name, MailAttemptIndex.MessageIdIndexName, MailAttemptIndex.MailIdIndexName]);
        }

        [Fact]
        public async Task The_background_ensure_runs_once_per_tenant_and_never_waits()
        {
            // P2, H16: started in the background, never awaited by the caller; settled tenants are not asked again.
            var fake = new FakeMailBoxIndexes();
            var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            fake.Indexes.Setup(i => i.CreateOneAsync(AnyModel, It.IsAny<CreateOneIndexOptions>(), It.IsAny<CancellationToken>())).Returns(gate.Task);
            var index = new MailAttemptIndex(fake.Provider.Object, _log);

            index.EnsureInBackground("tenant-a");
            index.EnsureInBackground("tenant-a");
            Wait(() => fake.Calls == 1);
            fake.Calls.Should().Be(1, "one ensure at a time per tenant, and the caller did not wait for it");

            gate.SetResult("ok");
            Wait(() => fake.Calls == 2);
            index.EnsureInBackground("tenant-a");
            // A run started again would reach CreateOneAsync within this window.
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            fake.Calls.Should().Be(2, "MailId_1 and MessageId_1 once, then the tenant is settled");
        }

        [Fact]
        public async Task A_timeout_is_not_remembered_and_the_next_write_tries_again()
        {
            // C17
            var fake = new FakeMailBoxIndexes();
            fake.Indexes.SetupSequence(i => i.CreateOneAsync(AnyModel, It.IsAny<CreateOneIndexOptions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("A timeout occurred after 30000ms selecting a server."))
                .ReturnsAsync(MailAttemptIndex.MailIdIndexName)
                .ReturnsAsync(MailAttemptIndex.MessageIdIndexName);
            var index = new MailAttemptIndex(fake.Provider.Object, _log);

            index.EnsureInBackground("tenant-a");
            Wait(() => _log.Entries.Count == 1);
            _log.Entries.Single().Level.Should().Be(LogLevel.Warning);
            _log.Entries.Single().Message.Should().Contain("TimeoutException").And.Contain("tries again");

            Wait(() => TryStart(index, fake, 3));
            (await index.EnsureAsync("tenant-a", CancellationToken.None)).Should().Be(MailAttemptIndexState.Present);
            fake.Calls.Should().Be(3);
        }

        /// <summary>Starts the background ensure until it has made <paramref name="calls"/> calls (the previous run may still be ending).</summary>
        private static bool TryStart(MailAttemptIndex index, FakeMailBoxIndexes fake, int calls)
        {
            index.EnsureInBackground("tenant-a");
            return fake.Calls >= calls;
        }

        [Theory]
        [InlineData(85, "IndexOptionsConflict")]
        [InlineData(86, "IndexKeySpecsConflict")]
        [InlineData(13, "Unauthorized")]
        [InlineData(11000, "DuplicateKey")]
        public async Task A_refusal_is_remembered_and_logged_once(int code, string codeName)
        {
            // C5
            var fake = new FakeMailBoxIndexes();
            fake.Indexes.Setup(i => i.CreateOneAsync(AnyModel, It.IsAny<CreateOneIndexOptions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(FakeMailBoxIndexes.CommandError(code, codeName));
            var index = new MailAttemptIndex(fake.Provider.Object, _log);

            (await index.EnsureAsync("tenant-a", CancellationToken.None)).Should().Be(MailAttemptIndexState.Refused);
            (await index.EnsureAsync("tenant-a", CancellationToken.None)).Should().Be(MailAttemptIndexState.Refused);
            index.EnsureInBackground("tenant-a");

            fake.Calls.Should().Be(2, "each index is tried once, then the refusal is remembered");
            var warning = _log.Entries.Should().ContainSingle("one warning per tenant").Subject;
            warning.Level.Should().Be(LogLevel.Warning);
            warning.Message.Should().Contain(codeName).And.Contain(MailAttemptIndex.MailIdIndexName).And.Contain(MailAttemptIndex.MessageIdIndexName);
        }

        [Fact]
        public async Task A_refusal_next_to_a_timeout_is_logged_only_when_the_tenant_settles()
        {
            // C5, C17: a refusal of one index and a timeout of the other settle nothing and log nothing yet.
            var fake = new FakeMailBoxIndexes();
            fake.Indexes.SetupSequence(i => i.CreateOneAsync(AnyModel, It.IsAny<CreateOneIndexOptions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(FakeMailBoxIndexes.CommandError(85, "IndexOptionsConflict"))
                .ThrowsAsync(new TimeoutException("server selection"))
                .ThrowsAsync(FakeMailBoxIndexes.CommandError(85, "IndexOptionsConflict"))
                .ReturnsAsync(MailAttemptIndex.MessageIdIndexName);
            var index = new MailAttemptIndex(fake.Provider.Object, _log);

            var first = () => index.EnsureAsync("tenant-a", CancellationToken.None);
            await first.Should().ThrowAsync<TimeoutException>();
            _log.Entries.Should().BeEmpty();

            (await index.EnsureAsync("tenant-a", CancellationToken.None)).Should().Be(MailAttemptIndexState.Refused);
            _log.Entries.Should().ContainSingle().Which.Message.Should().Contain(MailAttemptIndex.MailIdIndexName).And.NotContain(MailAttemptIndex.MessageIdIndexName);
        }

        [Fact]
        public async Task Another_command_error_is_not_remembered()
        {
            var fake = new FakeMailBoxIndexes();
            fake.Indexes.SetupSequence(i => i.CreateOneAsync(AnyModel, It.IsAny<CreateOneIndexOptions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(FakeMailBoxIndexes.CommandError(91, "ShutdownInProgress"))
                .ReturnsAsync(MailAttemptIndex.MailIdIndexName)
                .ReturnsAsync(MailAttemptIndex.MessageIdIndexName);
            var index = new MailAttemptIndex(fake.Provider.Object, _log);

            var first = () => index.EnsureAsync("tenant-a", CancellationToken.None);
            await first.Should().ThrowAsync<MongoCommandException>();

            (await index.EnsureAsync("tenant-a", CancellationToken.None)).Should().Be(MailAttemptIndexState.Present);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(" ")]
        public void A_blank_tenant_starts_nothing(string? tenant)
        {
            var fake = new FakeMailBoxIndexes();
            var index = new MailAttemptIndex(fake.Provider.Object, _log);

            index.EnsureInBackground(tenant!);

            fake.Provider.Invocations.Should().BeEmpty();
        }
    }
}
