using System.Net;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monitor.DomainService.Health;
using Moq;
using StackExchange.Redis;

namespace Api.Tests.Monitor;

/// <summary>
/// Design §9.2: heartbeat deadlines live in Redis, so any Api replica can take <c>GET Health/Ping/{id}</c> and the
/// checker in Monitor.Worker sees it; the health-check loop itself never runs in the Api.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HeartbeatTests(ApiFactory api)
{
    [Fact]
    public void The_Api_keeps_heartbeats_in_Redis()
    {
        api.Services.GetRequiredService<IHeartbeatStore>().Should().BeOfType<RedisHeartbeatStore>();
    }

    [Fact]
    public async Task A_ping_sent_to_one_Api_instance_is_returned_by_another()
    {
        var itemId = "hb-" + Guid.NewGuid().ToString("N");
        using var client = api.CreateTenantClient();

        // Instance A: the real Api, anonymous, as an external probe calls it.
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        using var response = await client.GetAsync($"/api/monitor/Health/Ping/{itemId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        // Instance B: another process's store on the same Redis.
        await using var redis = await ConnectionMultiplexer.ConnectAsync(api.EnvironmentValues()["BlocksSecret__CacheConnectionString"]);
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(redis.GetDatabase());
        var other = new RedisHeartbeatStore(cache.Object);

        var lastPing = await other.GetLastPingAsync(itemId);

        lastPing.Should().NotBeNull("the ping recorded by instance A is visible to instance B");
        lastPing!.Value.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTimeOffset.UtcNow.AddSeconds(1));
    }

    [Fact]
    public void The_Api_runs_no_health_check_loop()
    {
        var hosted = api.ServiceDescriptors
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType ?? d.ImplementationInstance?.GetType())
            .ToList();

        hosted.Should().NotContain(t => t != null && t.Name == "HealthCheckBackgroundWorker");
        hosted.Should().NotContain(t => t != null && t.Assembly == typeof(IHeartbeatStore).Assembly,
            "Monitor.DomainService background work runs only in Monitor.Worker");
    }
}
