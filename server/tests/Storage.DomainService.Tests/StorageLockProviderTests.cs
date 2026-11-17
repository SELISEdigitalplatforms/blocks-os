using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using Storage.DomainService.Services;

namespace Storage.DomainService.Tests;

public class StorageLockProviderTests
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_held_key_cannot_be_taken_again_until_it_is_released()
    {
        var locks = new InProcessStorageLockProvider();

        var first = await locks.TryAcquireAsync("file-1", Ttl);
        first.Should().NotBeNull();
        (await locks.TryAcquireAsync("file-1", Ttl)).Should().BeNull("the key is held");
        var other = await locks.TryAcquireAsync("file-2", Ttl);
        other.Should().NotBeNull("another key is free");

        await first!.DisposeAsync();
        var again = await locks.TryAcquireAsync("file-1", Ttl);
        again.Should().NotBeNull("released");

        await other!.DisposeAsync();
        await again!.DisposeAsync();
    }

    [Fact]
    public async Task A_lease_that_ran_out_can_be_taken_over_and_the_old_holder_cannot_release_the_new_one()
    {
        var time = new ManualTimeProvider();
        var locks = new InProcessStorageLockProvider(time);

        var crashed = await locks.TryAcquireAsync("file-1", Ttl);
        time.Advance(Ttl + TimeSpan.FromSeconds(1));
        var successor = await locks.TryAcquireAsync("file-1", Ttl);
        successor.Should().NotBeNull("the first lease expired");

        await crashed!.DisposeAsync();
        (await locks.TryAcquireAsync("file-1", Ttl)).Should().BeNull("the expired holder's release must not free its successor");
        await successor!.DisposeAsync();
    }

    [Fact]
    public async Task Disposing_twice_releases_once()
    {
        var locks = new InProcessStorageLockProvider();
        var first = await locks.TryAcquireAsync("file-1", Ttl);
        await first!.DisposeAsync();
        var second = await locks.TryAcquireAsync("file-1", Ttl);

        await first.DisposeAsync();

        (await locks.TryAcquireAsync("file-1", Ttl)).Should().BeNull("the second holder still holds it");
        await second!.DisposeAsync();
    }

    [Fact]
    public async Task A_blank_key_or_a_non_positive_ttl_is_refused()
    {
        var locks = new InProcessStorageLockProvider();

        await FluentActions.Awaiting(async () => await locks.TryAcquireAsync(" ", Ttl)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(async () => await locks.TryAcquireAsync("k", TimeSpan.Zero)).Should().ThrowAsync<ArgumentOutOfRangeException>();
    }
}
