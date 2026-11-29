using Blocks.Genesis;
using FluentAssertions;
using MongoDB.Driver;

namespace Workers.Tests.SchedulerHost;

/// <summary>
/// <c>ScheduleRepository.IsTenantActiveAsync</c> on real Mongo (no Redis). The registry, the reseed and every fire ask it
/// whether a tenant may have jobs; it must agree with the reseed's listing, which reads enabled records only.
/// </summary>
public sealed class TenantActiveTests
{
    [Fact]
    public async Task An_enabled_tenant_is_active()
    {
        using var world = new SchedulerWorld();

        (await world.NewRepository().IsTenantActiveAsync(world.TenantId)).Should().BeTrue();
    }

    /// <summary>
    /// Disabled duplicate records are kept by design; prod has one stored ahead of the enabled record for the same tenant id. A first-match read saw the
    /// disabled copy, so every apply removed the tenant's jobs and every fire was skipped.
    /// </summary>
    [Fact]
    public async Task A_disabled_duplicate_stored_first_does_not_hide_the_enabled_record()
    {
        using var world = new SchedulerWorld();
        world.PutDisabledDuplicateFirst();
        world.Mongo.Collection<Tenant>("Tenants").Find(Builders<Tenant>.Filter.Eq(t => t.TenantId, world.TenantId))
            .First().IsDisabled.Should().BeTrue("the setup must store the disabled copy first");

        (await world.NewRepository().IsTenantActiveAsync(world.TenantId)).Should().BeTrue();
    }

    [Fact]
    public async Task Disabled_removed_and_blank_tenants_are_not_active()
    {
        using var world = new SchedulerWorld();
        var disabled = world.AddTenant(disabled: true);
        var repository = world.NewRepository();

        (await repository.IsTenantActiveAsync(disabled)).Should().BeFalse();
        (await repository.IsTenantActiveAsync("tenant-removed-" + Guid.NewGuid().ToString("N")[..6])).Should().BeFalse();
        (await repository.IsTenantActiveAsync(" ")).Should().BeFalse();
    }
}
