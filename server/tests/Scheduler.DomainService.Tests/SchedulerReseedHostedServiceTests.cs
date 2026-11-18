using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Tests
{
    /// <summary>
    /// The startup reseed is retried until it works, with 2, 4, 8, 16, 32 and then 60 s between attempts (design §9.2:
    /// a reseed failure retries instead of stopping the host; other replicas keep firing meanwhile). Stopping the host
    /// during a wait ends it quietly.
    /// </summary>
    public sealed class SchedulerReseedHostedServiceTests : IDisposable
    {
        private readonly Mock<IScheduleJobRegistry> _registry = new();
        private readonly Mock<ILogger<SchedulerReseedHostedService>> _logger = new();
        private readonly int _exitCodeBefore = Environment.ExitCode;

        public SchedulerReseedHostedServiceTests()
        {
            // The service logs through [LoggerMessage] methods, which ask IsEnabled first.
            _logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        }

        public void Dispose() => Environment.ExitCode = _exitCodeBefore;

        private SchedulerReseedHostedService Create(TimeProvider clock) => new(_registry.Object, clock, _logger.Object);

        private static async Task RunAsync(SchedulerReseedHostedService service)
        {
            await service.StartAsync(CancellationToken.None);
            await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        }

        [Fact]
        public async Task A_reseed_that_works_at_once_registers_and_keeps_running()
        {
            var clock = new RecordingClock(fire: true);

            await RunAsync(Create(clock));

            _registry.Verify(r => r.RegisterAllAsync(It.IsAny<CancellationToken>()), Times.Once);
            clock.Delays.Should().BeEmpty();
            VerifyLogged(LogLevel.Information, Times.AtLeastOnce());
        }

        [Fact]
        public async Task Two_failures_then_a_success_registers()
        {
            var clock = new RecordingClock(fire: true);
            _registry.SetupSequence(r => r.RegisterAllAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("mongo down"))
                .ThrowsAsync(new TimeoutException("mongo down"))
                .Returns(Task.CompletedTask);

            await RunAsync(Create(clock));

            _registry.Verify(r => r.RegisterAllAsync(It.IsAny<CancellationToken>()), Times.Exactly(3));
            clock.Delays.Should().Equal(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4));
            VerifyLogged(LogLevel.Warning, Times.Exactly(2));
            VerifyLogged(LogLevel.Error, Times.Never());
            Environment.ExitCode.Should().Be(_exitCodeBefore);
        }

        [Fact]
        public async Task Many_failures_keep_retrying_with_capped_waits_and_never_stop_the_host()
        {
            var clock = new RecordingClock(fire: true);
            var sequence = _registry.SetupSequence(r => r.RegisterAllAsync(It.IsAny<CancellationToken>()));
            for (var i = 0; i < 8; i++)
            {
                sequence = sequence.ThrowsAsync(new TimeoutException("redis down"));
            }

            sequence.Returns(Task.CompletedTask);

            await RunAsync(Create(clock));

            _registry.Verify(r => r.RegisterAllAsync(It.IsAny<CancellationToken>()), Times.Exactly(9));
            clock.Delays.Should().Equal(
                TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16),
                TimeSpan.FromSeconds(32), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
            VerifyLogged(LogLevel.Warning, Times.Exactly(8));
            Environment.ExitCode.Should().Be(_exitCodeBefore, "the host is never told to exit");
        }

        [Fact]
        public async Task After_a_partial_failure_only_the_failed_schedules_are_retried()
        {
            var clock = new RecordingClock(fire: true);
            ScheduleRef[] failed = [new("t1", "s2"), new("t2", "s9")];
            _registry.Setup(r => r.RegisterAllAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new ScheduleApplyIncompleteException(failed, [new TimeoutException("lock")]));
            var retried = new List<IReadOnlyCollection<ScheduleRef>>();
            _registry.Setup(r => r.ApplyManyAsync(It.IsAny<IReadOnlyCollection<ScheduleRef>>(), It.IsAny<CancellationToken>()))
                .Callback<IReadOnlyCollection<ScheduleRef>, CancellationToken>((s, _) => retried.Add(s))
                .Returns(Task.CompletedTask);

            await RunAsync(Create(clock));

            _registry.Verify(r => r.RegisterAllAsync(It.IsAny<CancellationToken>()), Times.Once);
            retried.Should().ContainSingle().Which.Should().BeEquivalentTo(failed);
            clock.Delays.Should().Equal(TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task Stopping_during_a_wait_ends_the_retries_quietly()
        {
            var clock = new RecordingClock(fire: false);
            _registry.Setup(r => r.RegisterAllAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("mongo down"));
            var service = Create(clock);

            await service.StartAsync(CancellationToken.None);
            await clock.FirstDelayRequested.WaitAsync(TimeSpan.FromSeconds(10));
            await service.StopAsync(CancellationToken.None);

            service.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
            _registry.Verify(r => r.RegisterAllAsync(It.IsAny<CancellationToken>()), Times.Once);
            VerifyLogged(LogLevel.Error, Times.Never());
            Environment.ExitCode.Should().Be(_exitCodeBefore);
        }

        private void VerifyLogged(LogLevel level, Times times) =>
            _logger.Verify(l => l.Log(
                level,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), times);

        /// <summary>
        /// Records every wait the service asks for. With <c>fire</c> the wait ends at once (on the thread pool,
        /// as a real timer would); without it the wait never ends on its own.
        /// </summary>
        private sealed class RecordingClock(bool fire) : TimeProvider
        {
            private readonly TaskCompletionSource _firstDelay = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public List<TimeSpan> Delays { get; } = [];

            public Task FirstDelayRequested => _firstDelay.Task;

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                lock (Delays)
                {
                    Delays.Add(dueTime);
                }
                _firstDelay.TrySetResult();
                if (fire)
                {
                    ThreadPool.QueueUserWorkItem(_ => callback(state));
                }
                return new IdleTimer();
            }

            private sealed class IdleTimer : ITimer
            {
                public bool Change(TimeSpan dueTime, TimeSpan period) => true;

                public void Dispose()
                {
                }

                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }
        }
    }
}
