using Blocks.Distributed;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monitor.DomainService.Health.Services;
using Moq;
using StackExchange.Redis;

namespace Api.Tests.Monitor;

/// <summary>
/// A heartbeat config saved, updated or deleted through the Api (<c>HealthConfigurationService</c> then reloads the
/// health checks) reaches the checker, which runs in Monitor.Worker: the Api's reload publishes
/// <c>monitor:config-changed</c> and the worker's leader reloads (design §9.2). On the old host the checker ran in the
/// Api's own process, so the in-process reload was enough.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HeartbeatConfigSignalTests(ApiFactory api)
{
    [Fact]
    public async Task A_heartbeat_config_change_in_the_Api_signals_the_worker_leader()
    {
        await using var redis = await ConnectionMultiplexer.ConnectAsync(api.EnvironmentValues()["BlocksSecret__CacheConnectionString"]);
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(() => redis.GetDatabase());
        // The worker's side: the default Blocks.Distributed options, as Monitor.Worker registers them.
        var worker = new RedisClusterSignal(cache.Object, Options.Create(new DistributedOptions()), NullLogger<RedisClusterSignal>.Instance);
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = worker.Subscribe("monitor:config-changed", payload =>
        {
            received.TrySetResult(payload);
            return Task.CompletedTask;
        });
        await Task.Delay(300); // the subscription is set up in the background

        // What HealthConfigurationService calls after a save, update or delete.
        await api.Services.GetRequiredService<HealthCheckService>().LoadMonitorsFromDatabaseAsync();

        (await received.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().NotBeNull();
    }

    [Fact]
    public void The_Api_signals_on_the_channel_the_worker_leader_listens_on()
    {
        Api.Composition.Monitor.SignallingHealthCheckService.ConfigChangedChannel
            .Should().Be(global::Monitor.DomainService.Shared.Utilities.MonitorConstants.ConfigChangedChannel);
    }
}
