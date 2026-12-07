using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Scheduler.DomainService.Services;
using Scheduler.DomainService.Utils;

namespace Workers.Tests.SchedulerHost;

/// <summary>
/// What an apply must never do, on real Mongo and Redis: remove schedules because the image has no time-zone data,
/// keep firing for a disabled or removed tenant, or read the schedule as the user who sent the message.
/// </summary>
[Collection(SchedulerCollection.Name)]
public sealed class SchedulerGuardTests(SchedulerRedisFixture redis)
{
    [Fact]
    public void This_machine_has_time_zone_data()
    {
        ScheduleTimeZones.ZoneDataAvailable().Should().BeTrue("the probe resolves Asia/Dhaka here");
    }

    /// <summary>
    /// An image without tzdata resolves no IANA zone, so every non-UTC schedule would look "unknown" and be removed.
    /// The registry refuses to reseed or apply at all, logs an Error, and leaves every job as it is.
    /// </summary>
    [Fact]
    public async Task Without_time_zone_data_nothing_is_reseeded_or_removed()
    {
        using var world = new SchedulerWorld();
        var setup = new ReplicaSetup { ZoneDataAvailable = () => false };
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString, setup: setup);
        var dhaka = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), timeZone: "Asia/Dhaka")).ItemId;
        var gone = SchedulerWorld.NewScheduleId();
        world.SeedJob(replica.Storage, dhaka);
        world.SeedJob(replica.Storage, gone);

        var reseed = () => replica.Registry.RegisterAllAsync(CancellationToken.None);
        var apply = () => replica.Registry.ApplyScheduleAsync(world.TenantId, gone, CancellationToken.None);

        await reseed.Should().ThrowAsync<TimeZoneDataMissingException>();
        await apply.Should().ThrowAsync<TimeZoneDataMissingException>();
        SchedulerWorld.Jobs(replica.Storage).Keys.Should().BeEquivalentTo([world.JobId(dhaka), world.JobId(gone)]);
        setup.Log.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("time zone data", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The old reseed loaded enabled tenants only. A job of a disabled tenant and one of a tenant that no longer exists
    /// (their schedules still stored and active) are both removed, and the reseed still succeeds.
    /// </summary>
    [Fact]
    public async Task Reseed_removes_jobs_of_disabled_and_removed_tenants_without_failing()
    {
        using var world = new SchedulerWorld();
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var active = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        var disabledTenant = world.AddTenant(disabled: true);
        var removedTenant = "tenant-removed-" + Guid.NewGuid().ToString("N")[..6];
        var ofDisabled = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        var ofRemoved = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        world.SeedJob(replica.Storage, ofDisabled, tenantId: disabledTenant);
        world.SeedJob(replica.Storage, ofRemoved, tenantId: removedTenant);

        await replica.Registry.RegisterAllAsync(CancellationToken.None);

        // All tenants share one test database, so the enabled tenant reads all three schedules as its own and registers
        // them; the disabled and the removed tenant's jobs are gone.
        SchedulerWorld.Jobs(replica.Storage).Keys.Should().BeEquivalentTo(
            [world.JobId(active), world.JobId(ofDisabled), world.JobId(ofRemoved)]);
    }

    [Fact]
    public async Task A_fire_for_a_disabled_or_removed_tenant_sends_nothing()
    {
        using var world = new SchedulerWorld();
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        var disabledTenant = world.AddTenant(disabled: true);

        await replica.Publisher.Publish(id, disabledTenant);
        await replica.Publisher.Publish(id, "tenant-removed-" + Guid.NewGuid().ToString("N")[..6]);
        world.Sent.Should().BeEmpty();

        await replica.Publisher.Publish(id, world.TenantId);
        world.Sent.Should().ContainSingle("the enabled tenant still fires");
    }

    /// <summary>
    /// The registry holds a disabled record and the enabled one for the same tenant id, the disabled one first. The
    /// tenant is active: the reseed and an apply register its job, and a fire sends.
    /// </summary>
    [Fact]
    public async Task A_disabled_duplicate_tenant_record_does_not_hide_the_enabled_one()
    {
        using var world = new SchedulerWorld();
        world.PutDisabledDuplicateFirst();
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var reseeded = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;

        await replica.Registry.RegisterAllAsync(CancellationToken.None);
        SchedulerWorld.Jobs(replica.Storage).Keys.Should().Contain(world.JobId(reseeded));

        var applied = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        await replica.Registry.ApplyScheduleAsync(world.TenantId, applied, CancellationToken.None);
        SchedulerWorld.Jobs(replica.Storage).Keys.Should().Contain(world.JobId(applied));

        await replica.Publisher.Publish(reseeded, world.TenantId);
        world.Sent.Should().ContainSingle("the tenant has an enabled record");
    }

    /// <summary>
    /// Genesis hands a consumer the sender's context. The schedule must be read with system scope (no user), so a
    /// user's data-access policy can never hide it and make the apply remove its job; the caller's context is kept.
    /// </summary>
    [Fact]
    public async Task The_schedule_is_read_with_system_scope_not_as_the_sender()
    {
        using var world = new SchedulerWorld();
        var recording = new ContextRecordingRepository(world.NewRepository());
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString, repository: recording);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;

        TestBlocksContext.Set(world.TenantId, "user-who-saved-it");
        try
        {
            await replica.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None);

            recording.Seen.Should().NotBeEmpty();
            recording.Seen.Should().OnlyContain(c => c == null || !c.IsAuthenticated, "the read runs without the sender's user");
            BlocksContext.GetContext()!.UserId.Should().Be("user-who-saved-it", "the caller's context is restored");
        }
        finally
        {
            TestBlocksContext.Clear();
        }

        SchedulerWorld.Jobs(replica.Storage).Keys.Should().Equal(world.JobId(id));
    }

    private sealed class ContextRecordingRepository(Scheduler.DomainService.Repositories.IScheduleRepository inner)
        : Scheduler.DomainService.Repositories.IScheduleRepository
    {
        public List<BlocksContext?> Seen { get; } = [];

        public async Task<Schedule?> GetByIdAsync(string scheduleId, string tenantId = "")
        {
            Seen.Add(BlocksContext.GetContext());
            return await inner.GetByIdAsync(scheduleId, tenantId);
        }

        public Task<bool> IsTenantActiveAsync(string tenantId) => inner.IsTenantActiveAsync(tenantId);
        public Task CreateAsync(Schedule schedule) => inner.CreateAsync(schedule);
        public Task UpdateAsync(Schedule schedule) => inner.UpdateAsync(schedule);
        public Task<bool> DeleteAsync(string itemId, string tenantId = "") => inner.DeleteAsync(itemId, tenantId);
        public Task<List<Scheduler.DomainService.Dtos.SchedularDto>> GetSchedulesFromAllTenantsAsync() => inner.GetSchedulesFromAllTenantsAsync();

        public Task<(List<Schedule>? Items, long TotalCount)> GetAllAsync(string searchKey, int pageNumber, int pageSize, ScheduleKind? scheduleKind = null) =>
            inner.GetAllAsync(searchKey, pageNumber, pageSize, scheduleKind);

        public Task<Scheduler.DomainService.Repositories.ScheduleExportRead> GetApplicationForExportAsync(IReadOnlyCollection<string>? itemIds, int limit) =>
            inner.GetApplicationForExportAsync(itemIds, limit);

        public Task<IReadOnlySet<string>> GetApplicationNamesAsync(IReadOnlyCollection<string> names) => inner.GetApplicationNamesAsync(names);
    }
}
