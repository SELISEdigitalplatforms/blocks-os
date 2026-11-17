using Blocks.Distributed;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Hangfire;
using Hangfire.Common;
using Hangfire.MemoryStorage;
using Microsoft.Extensions.Logging;
using Moq;
using Scheduler.DomainService.Dtos;
using Scheduler.DomainService.Repositories;
using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Tests
{
    /// <summary>
    /// <see cref="ScheduleJobRegistry"/>: what one apply registers (time zone, misfire handling, the unresolvable-zone
    /// path, SPEC6 §5.4). The lock here always grants; the lock, Redis and shared-storage behaviour is tested against
    /// real Redis and Mongo in <c>Workers.Tests/Scheduler</c>.
    /// </summary>
    public class ScheduleJobRegistryTests
    {
        private readonly Mock<IScheduleRepository> _repository = new();
        private readonly Mock<IRecurringJobManager> _jobs = new();
        private readonly ScheduleJobRegistry _registry;
        private readonly List<(string Id, Job Job, string Cron, RecurringJobOptions Options)> _registered = [];

        public ScheduleJobRegistryTests()
        {
            _repository.Setup(r => r.IsTenantActiveAsync(It.IsAny<string>())).ReturnsAsync(true);
            _jobs.Setup(j => j.AddOrUpdate(It.IsAny<string>(), It.IsAny<Job>(), It.IsAny<string>(), It.IsAny<RecurringJobOptions>()))
                .Callback<string, Job, string, RecurringJobOptions>((id, job, cron, options) =>
                {
                    lock (_registered) // a reseed applies several schedules at once
                    {
                        _registered.Add((id, job, cron, options));
                    }
                });
            _registry = new ScheduleJobRegistry(
                _repository.Object, _jobs.Object, new MemoryStorage(), new GrantingLock(), Mock.Of<ILogger<ScheduleJobRegistry>>());
        }

        private static Schedule Schedule(string id, string? timeZone, bool isActive = true) => new()
        {
            ItemId = id,
            IsActive = isActive,
            CronExpression = "0 9 * * *",
            TimeZone = timeZone,
            Kind = ScheduleKind.Application,
        };

        private void Stored(Schedule schedule) =>
            _repository.Setup(r => r.GetByIdAsync(schedule.ItemId, "t1")).ReturnsAsync(schedule);

        [Fact]
        public async Task Apply_RegistersInTheStoredZone_IgnoringMisfires()
        {
            Stored(Schedule("s1", "Asia/Dhaka"));

            await _registry.ApplyScheduleAsync("t1", "s1", CancellationToken.None);

            var job = _registered.Should().ContainSingle().Subject;
            job.Id.Should().Be("s1-t1");
            job.Cron.Should().Be("0 9 * * *");
            job.Options.TimeZone.GetUtcOffset(new DateTime(2026, 10, 26, 0, 0, 0, DateTimeKind.Utc)).Should().Be(TimeSpan.FromHours(6));
            job.Options.MisfireHandling.Should().Be(MisfireHandlingMode.Ignorable);
            job.Job.Type.Should().Be(typeof(SchedulePublisherService));
            job.Job.Method.Name.Should().Be(nameof(SchedulePublisherService.Publish));
            job.Job.Args.Should().Equal("s1", "t1");
        }

        [Fact]
        public async Task Apply_NullZone_RegistersInUtc_AsToday()
        {
            Stored(Schedule("s1", null));

            await _registry.ApplyScheduleAsync("t1", "s1", CancellationToken.None);

            _registered.Should().ContainSingle().Which.Options.TimeZone.Should().Be(TimeZoneInfo.Utc);
        }

        [Fact]
        public async Task Apply_UnknownZone_RemovesTheJob_NeverFallsBackToUtc_AndDoesNotThrow()
        {
            Stored(Schedule("s1", "Mars/Olympus"));

            await _registry.Invoking(r => r.ApplyScheduleAsync("t1", "s1", CancellationToken.None)).Should().NotThrowAsync();

            _registered.Should().BeEmpty();
            _jobs.Verify(j => j.RemoveIfExists("s1-t1"), Times.Once);
        }

        [Fact]
        public async Task Apply_Inactive_RemovesTheJob()
        {
            Stored(Schedule("s1", "Asia/Dhaka", isActive: false));

            await _registry.ApplyScheduleAsync("t1", "s1", CancellationToken.None);

            _registered.Should().BeEmpty();
            _jobs.Verify(j => j.RemoveIfExists("s1-t1"), Times.Once);
        }

        [Theory]
        [InlineData("not a cron")]
        [InlineData("61 * * * *")]
        [InlineData("")]
        public async Task Apply_InvalidCron_RemovesTheJob_NotifiesTheOwner_AndDoesNotThrow(string cron)
        {
            var sender = new Mock<DataAccess.InternalService.Notifications.IBuiltInNotificationSender>();
            var registry = new ScheduleJobRegistry(
                _repository.Object, _jobs.Object, new MemoryStorage(), new GrantingLock(), Mock.Of<ILogger<ScheduleJobRegistry>>(),
                builtInNotifications: sender.Object);
            var schedule = Schedule("s1", null);
            schedule.CronExpression = cron;
            schedule.Kind = ScheduleKind.Internal;
            schedule.CreatedBy = "owner-1";
            Stored(schedule);

            await registry.Invoking(r => r.ApplyScheduleAsync("t1", "s1", CancellationToken.None)).Should().NotThrowAsync();

            _registered.Should().BeEmpty();
            _jobs.Verify(j => j.RemoveIfExists("s1-t1"), Times.Once);
            sender.Verify(s => s.SendAsync("t1", It.IsAny<string>(), It.Is<IReadOnlyCollection<string>?>(u => u != null && u.Contains("owner-1")),
                It.IsAny<DataAccess.InternalService.Notifications.BuiltInNotificationPayload>(), "s1", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Apply_Missing_RemovesTheJob()
        {
            await _registry.ApplyScheduleAsync("t1", "s1", CancellationToken.None);

            _registered.Should().BeEmpty();
            _jobs.Verify(j => j.RemoveIfExists("s1-t1"), Times.Once);
        }

        [Fact]
        public async Task Reseed_SkipsAnUnknownZone_AndRegistersTheRest()
        {
            _repository.Setup(r => r.GetSchedulesFromAllTenantsAsync()).ReturnsAsync(
            [
                new SchedularDto
                {
                    TenantId = "t1",
                    Schedules = [Schedule("s1", null), Schedule("s2", "Mars/Olympus"), Schedule("s3", "America/New_York")],
                },
            ]);
            foreach (var schedule in (await _repository.Object.GetSchedulesFromAllTenantsAsync())[0].Schedules)
            {
                Stored(schedule);
            }

            await _registry.RegisterAllAsync(CancellationToken.None);

            _registered.Select(j => j.Id).Should().BeEquivalentTo("s1-t1", "s3-t1");
            _registered.Single(j => j.Id == "s1-t1").Options.TimeZone.Should().Be(TimeZoneInfo.Utc);
            _registered.Single(j => j.Id == "s3-t1").Options.TimeZone.Id.Should().Be(TimeZoneInfo.FindSystemTimeZoneById("America/New_York").Id);
            _jobs.Verify(j => j.RemoveIfExists("s2-t1"), Times.Once);
        }

        private sealed class GrantingLock : IDistributedLock
        {
            public Task<ILockHandle?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct) =>
                Task.FromResult<ILockHandle?>(new Handle());

            private sealed class Handle : ILockHandle
            {
                public bool IsHeld => true;

                public Task<bool> ExtendAsync(TimeSpan ttl) => Task.FromResult(true);

                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }
        }
    }
}
