using FluentAssertions;
using Functions.DomainService.TenantApp.Actions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StackExchange.Redis;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// One Action item to the tenant inbox: a failed write is tried again (Genesis never redelivers), a full inbox drops
    /// the item, a second delivery of the same key writes nothing.
    /// </summary>
    public sealed class ActionInboxDeliveryTests
    {
        private const string Tenant = "TENANTA";
        private static readonly InboxItem Item = new("notify", """{"id":1}""", "action.k1.notify", "evt-1");
        private readonly Mock<ITenantInboxWriter> _inbox = new();
        private readonly ImmediateTimeProvider _clock = new();

        public ActionInboxDeliveryTests()
        {
            _inbox.Setup(i => i.HasRoomAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _inbox.Setup(i => i.ClaimAsync(Tenant, Item.IdempotencyKey, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        }

        private ActionInboxDelivery Delivery() => new(_inbox.Object, NullLogger<ActionInboxDelivery>.Instance, _clock);

        private static RedisConnectionException Down() => new(ConnectionFailureType.SocketFailure, "redis down");

        [Fact]
        public async Task AWriteThatFailsOnce_IsTriedAgain_AndWritten()
        {
            _inbox.SetupSequence(i => i.WriteAsync(Tenant, Item, It.IsAny<CancellationToken>())).ThrowsAsync(Down()).Returns(Task.CompletedTask);

            (await Delivery().DeliverAsync(Tenant, Item)).Should().Be(InboxDeliveryResult.Written);

            _clock.Waits.Should().Equal(ActionInboxDelivery.RetryDelays[0]);
            _inbox.Verify(i => i.ClaimAsync(Tenant, Item.IdempotencyKey, It.IsAny<CancellationToken>()), Times.Once, "the marker is taken once, not again on the retry");
        }

        [Fact]
        public async Task AWriteThatAlwaysFails_GivesUpAfterTheLastWait_AndGivesTheMarkerBack()
        {
            _inbox.Setup(i => i.WriteAsync(Tenant, Item, It.IsAny<CancellationToken>())).ThrowsAsync(Down());

            (await Delivery().DeliverAsync(Tenant, Item)).Should().Be(InboxDeliveryResult.Failed);

            _clock.Waits.Should().Equal(ActionInboxDelivery.RetryDelays);
            _inbox.Verify(i => i.WriteAsync(Tenant, Item, It.IsAny<CancellationToken>()), Times.Exactly(ActionInboxDelivery.RetryDelays.Length + 1));
            _inbox.Verify(i => i.ReleaseAsync(Tenant, Item.IdempotencyKey, It.IsAny<CancellationToken>()), Times.Once, "a later delivery must still be able to write it");
        }

        [Fact]
        public async Task AFullInbox_DropsTheItem_WithoutWriting()
        {
            _inbox.Setup(i => i.HasRoomAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(false);

            (await Delivery().DeliverAsync(Tenant, Item)).Should().Be(InboxDeliveryResult.InboxFull);

            _inbox.Verify(i => i.WriteAsync(It.IsAny<string>(), It.IsAny<InboxItem>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ASecondDeliveryOfTheSameKey_WritesNothing()
        {
            _inbox.Setup(i => i.ClaimAsync(Tenant, Item.IdempotencyKey, It.IsAny<CancellationToken>())).ReturnsAsync(false);

            (await Delivery().DeliverAsync(Tenant, Item)).Should().Be(InboxDeliveryResult.Duplicate);

            _inbox.Verify(i => i.WriteAsync(It.IsAny<string>(), It.IsAny<InboxItem>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        /// <summary>Fires every timer at once and keeps the waits asked for.</summary>
        private sealed class ImmediateTimeProvider : TimeProvider
        {
            public List<TimeSpan> Waits { get; } = [];

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                lock (Waits) Waits.Add(dueTime);
                ThreadPool.QueueUserWorkItem(_ => callback(state));
                return new NoTimer();
            }

            private sealed class NoTimer : ITimer
            {
                public bool Change(TimeSpan dueTime, TimeSpan period) => true;
                public void Dispose() { /* nothing to stop */ }
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }
        }
    }
}
