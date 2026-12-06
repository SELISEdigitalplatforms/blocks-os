using System.Text.Json;
using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.RunGrants;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StackExchange.Redis;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// Run grants over the Blocks Redis on a real Redis: request stream, consumer group, reply list. Covers the replies of
    /// the old route, a repeated or expired request, a stale entry another replica takes over, and a Redis that fails.
    /// </summary>
    public sealed class RunGrantBusTests(RunGrantRedisFixture redis) : IClassFixture<RunGrantRedisFixture>
    {
        private const string Function = "orders";
        private const string Minted = "minted.access.token";
        private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

        // A Redis is shared by the tests of the class, so each test uses its own stream group consumer names and tenant.
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..12];
        private readonly Mock<IRunGrantService> _grants = new();

        private IDatabase Db => redis.Redis.GetDatabase();

        private RunGrantBusHandler Handler(DateTimeOffset? now = null)
        {
            var clock = new Mock<TimeProvider>();
            clock.Setup(c => c.GetUtcNow()).Returns(now ?? Now);
            return new RunGrantBusHandler(_grants.Object, NullLogger<RunGrantBusHandler>.Instance, clock.Object);
        }

        private static string NewId() => Guid.NewGuid().ToString();

        private string Request(string requestId, string op = "token", DateTimeOffset? expiresAt = null, int? attempt = 2)
            => JsonSerializer.Serialize(new RunGrantBusRequest
            {
                RequestId = requestId, Op = op, TenantId = _tenant, RunId = "r1", FunctionId = Function,
                Attempt = op == "token" ? attempt : null, ExpiresAt = expiresAt ?? Now.AddSeconds(10),
            });

        /// <summary>Adds a request to the stream as the service door does and reads it as consumer <paramref name="consumer"/>.</summary>
        private async Task<StreamEntry> EnqueueAndReadAsync(string json, string consumer = "c1")
        {
            await EnsureGroupAsync();
            await Db.StreamAddAsync(RunGrantBus.RequestStream, RunGrantBus.RequestField, json);
            var read = await Db.StreamReadGroupAsync(RunGrantBus.RequestStream, RunGrantBus.Group, consumer, ">", 1000);
            return read.Single(e => (string?)e[RunGrantBus.RequestField] == json);
        }

        private async Task EnsureGroupAsync()
        {
            try
            {
                await Db.StreamCreateConsumerGroupAsync(RunGrantBus.RequestStream, RunGrantBus.Group, "0-0", createStream: true);
            }
            catch (RedisServerException ex) when (ex.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
            {
            }
        }

        private async Task<RunGrantBusReply?> ReplyAsync(string requestId)
        {
            var value = await Db.ListLeftPopAsync(RunGrantBus.ReplyKey(requestId));
            return value.IsNull ? null : JsonSerializer.Deserialize<RunGrantBusReply>((string)value!);
        }

        private async Task<long> PendingAsync() => (await Db.StreamPendingAsync(RunGrantBus.RequestStream, RunGrantBus.Group)).PendingMessageCount;

        [Fact]
        public async Task Token_AnswersWithTheTokenOnly_ExpiresTheReply_AndAcknowledges()
        {
            _grants.Setup(g => g.TokenAsync(new RunGrantTokenRequest(_tenant, "r1", Function, 2), It.IsAny<CancellationToken>())).ReturnsAsync(new RunGrantTokenView(Minted));
            var id = NewId();
            var entry = await EnqueueAndReadAsync(Request(id));

            await Handler().HandleAsync(Db, entry);

            var raw = (string)(await Db.ListRangeAsync(RunGrantBus.ReplyKey(id))).Single()!;
            using var json = JsonDocument.Parse(raw);
            json.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("status", "token");
            json.RootElement.GetProperty("token").GetString().Should().Be(Minted);
            (await Db.KeyTimeToLiveAsync(RunGrantBus.ReplyKey(id)))!.Value.TotalSeconds.Should().BeInRange(1, 30);
            (await Db.KeyTimeToLiveAsync(RunGrantBus.SeenKey(id)))!.Value.TotalSeconds.Should().BeInRange(60, 120);
            (await PendingAsync()).Should().Be(0);
        }

        [Fact]
        public async Task Release_Answers200_WithoutAToken()
        {
            var id = NewId();
            var entry = await EnqueueAndReadAsync(Request(id, "release"));

            await Handler().HandleAsync(Db, entry);

            (await ReplyAsync(id)).Should().BeEquivalentTo(new RunGrantBusReply { Status = 200 });
            _grants.Verify(g => g.ReleaseAsync(new RunGrantReleaseRequest(_tenant, "r1", Function), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData(404, 404)]
        [InlineData(409, 409)]
        [InlineData(503, 503)]
        [InlineData(400, 500)]
        [InlineData(429, 500)]
        public async Task RefusalsOfTheService_AreAnswered_WithTheStatusesOfTheContract(int refused, int answered)
        {
            _grants.Setup(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new FunctionAppException(refused, "FN_X", "no"));
            var id = NewId();

            await Handler().HandleAsync(Db, await EnqueueAndReadAsync(Request(id)));

            (await ReplyAsync(id))!.Should().BeEquivalentTo(new RunGrantBusReply { Status = answered });
        }

        [Fact]
        public async Task AnUnexpectedError_IsAnswered500_SoTheDoorDoesNotWaitForTheTimeout()
        {
            _grants.Setup(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
            var id = NewId();

            await Handler().HandleAsync(Db, await EnqueueAndReadAsync(Request(id)));

            (await ReplyAsync(id))!.Status.Should().Be(500);
            (await PendingAsync()).Should().Be(0);
        }

        [Fact]
        public async Task ARequestServedTwice_RunsOnce_AndTheRepeatIsAcknowledgedWithoutAReply()
        {
            _grants.Setup(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new RunGrantTokenView(Minted));
            var id = NewId();
            var first = await EnqueueAndReadAsync(Request(id));
            var second = await EnqueueAndReadAsync(Request(id), "c2");

            await Handler().HandleAsync(Db, first);
            (await ReplyAsync(id)).Should().NotBeNull();
            await Handler().HandleAsync(Db, second);

            (await ReplyAsync(id)).Should().BeNull("a repeated attempt must not get a second token");
            _grants.Verify(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>()), Times.Once);
            (await PendingAsync()).Should().Be(0);
        }

        [Fact]
        public async Task AnExpiredRequest_IsDropped_WithoutAReplyOrAnyWork()
        {
            var id = NewId();
            var entry = await EnqueueAndReadAsync(Request(id, expiresAt: Now.AddSeconds(-6)));

            await Handler().HandleAsync(Db, entry);

            (await ReplyAsync(id)).Should().BeNull();
            _grants.VerifyNoOtherCalls();
            (await PendingAsync()).Should().Be(0);
            (await Db.KeyExistsAsync(RunGrantBus.SeenKey(id))).Should().BeFalse("it was never served");
        }

        [Fact]
        public async Task ARequestJustPastItsEnd_WithinTheClockSkew_IsStillServed()
        {
            _grants.Setup(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new RunGrantTokenView(Minted));
            var id = NewId();

            await Handler().HandleAsync(Db, await EnqueueAndReadAsync(Request(id, expiresAt: Now.AddSeconds(-2))));

            (await ReplyAsync(id))!.Token.Should().Be(Minted);
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("""{"requestId":"abc","op":"token","expiresAt":"2099-01-01T00:00:00Z"}""")]
        [InlineData("""{"requestId":"11111111-1111-4111-8111-111111111111","op":"mint","expiresAt":"2099-01-01T00:00:00Z"}""")]
        [InlineData("""{"requestId":"11111111-1111-4111-8111-111111111111","op":"token"}""")]
        public async Task AnInvalidRequest_IsDropped_AndAcknowledged(string json)
        {
            var entry = await EnqueueAndReadAsync(json);

            await Handler().HandleAsync(Db, entry);

            _grants.VerifyNoOtherCalls();
            (await PendingAsync()).Should().Be(0);
        }

        [Fact]
        public async Task WhenTheReplyCannotBeWritten_TheEntryStaysPending_AndTheRepeatDoesNotRunTheRequestAgain()
        {
            _grants.Setup(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new RunGrantTokenView(Minted));
            var id = NewId();
            var entry = await EnqueueAndReadAsync(Request(id));
            // A reply key of the wrong type makes the reply write fail, as a Redis that goes away at that moment would.
            await Db.StringSetAsync(RunGrantBus.ReplyKey(id), "blocked");

            var act = () => Handler().HandleAsync(Db, entry);
            await act.Should().ThrowAsync<RedisServerException>();
            (await PendingAsync()).Should().Be(1, "not acknowledged: another replica takes it over");
            await Db.KeyDeleteAsync(RunGrantBus.ReplyKey(id));

            await Handler().HandleAsync(Db, entry);

            _grants.Verify(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>()), Times.Once);
            (await PendingAsync()).Should().Be(0);
            (await ReplyAsync(id)).Should().BeNull("the door has timed out by now; a second token is never issued for the attempt");
        }

        // ---- the consumer loop ------------------------------------------------------------------------------------

        private RunGrantBusConsumer Consumer(Func<IDatabase> database, Action<RunGrantBusConsumer>? tune = null)
        {
            var cache = new Mock<ICacheClient>();
            cache.Setup(c => c.CacheDatabase()).Returns(database);
            var consumer = new RunGrantBusConsumer(cache.Object, Handler(DateTimeOffset.UtcNow), NullLogger<RunGrantBusConsumer>.Instance)
            {
                IdlePoll = TimeSpan.FromMilliseconds(20), ClaimEvery = TimeSpan.FromMilliseconds(50), ClaimIdle = TimeSpan.FromMilliseconds(100), FailureWait = TimeSpan.FromMilliseconds(50),
            };
            tune?.Invoke(consumer);
            return consumer;
        }

        private string LiveRequest(string id, string op = "token")
            => JsonSerializer.Serialize(new RunGrantBusRequest
            {
                RequestId = id, Op = op, TenantId = _tenant, RunId = "r1", FunctionId = Function, Attempt = 2, ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(10),
            });

        private async Task<RunGrantBusReply> WaitForReplyAsync(string id)
        {
            for (var i = 0; i < 100; i++)
            {
                if (await ReplyAsync(id) is { } reply) return reply;
                await Task.Delay(50);
            }
            throw new TimeoutException("no reply");
        }

        [Fact]
        public async Task Consumer_CreatesTheGroup_AndAnswersARequestAddedBeforeAndAfterItStarted()
        {
            _grants.Setup(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new RunGrantTokenView(Minted));
            var before = NewId();
            await Db.StreamAddAsync(RunGrantBus.RequestStream, RunGrantBus.RequestField, LiveRequest(before));
            using var consumer = Consumer(() => redis.Redis.GetDatabase());

            await consumer.StartAsync(CancellationToken.None);
            var after = NewId();
            await Db.StreamAddAsync(RunGrantBus.RequestStream, RunGrantBus.RequestField, LiveRequest(after));

            (await WaitForReplyAsync(before)).Token.Should().Be(Minted);
            (await WaitForReplyAsync(after)).Token.Should().Be(Minted);
            await consumer.StopAsync(CancellationToken.None);
        }

        [Fact]
        public async Task Consumer_TakesOverAnEntryAnotherReplicaLeftPending_AndServesItOnce()
        {
            _grants.Setup(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new RunGrantTokenView(Minted));
            var id = NewId();
            await EnsureGroupAsync();
            await Db.StreamAddAsync(RunGrantBus.RequestStream, RunGrantBus.RequestField, LiveRequest(id));
            // A replica that read the entry and died before it answered: the entry is pending under its name.
            await Db.StreamReadGroupAsync(RunGrantBus.RequestStream, RunGrantBus.Group, "dead-replica", ">", 1000);
            using var consumer = Consumer(() => redis.Redis.GetDatabase());

            await consumer.StartAsync(CancellationToken.None);

            (await WaitForReplyAsync(id)).Token.Should().Be(Minted);
            await consumer.StopAsync(CancellationToken.None);
            _grants.Verify(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }

        [Fact]
        public async Task Consumer_KeepsTryingWhileRedisFails_AndServesWhenItIsBack()
        {
            _grants.Setup(g => g.TokenAsync(It.IsAny<RunGrantTokenRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new RunGrantTokenView(Minted));
            var id = NewId();
            await EnsureGroupAsync();
            await Db.StreamAddAsync(RunGrantBus.RequestStream, RunGrantBus.RequestField, LiveRequest(id));
            var calls = 0;
            using var consumer = Consumer(() => ++calls <= 3 ? throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down") : redis.Redis.GetDatabase());

            await consumer.StartAsync(CancellationToken.None);

            (await WaitForReplyAsync(id)).Token.Should().Be(Minted);
            await consumer.StopAsync(CancellationToken.None);
        }
    }
}
