using AliasTable;
using FluentAssertions;

namespace AliasTable.Tests;

/// <summary>
/// Heartbeat pings must reach the side whose checker runs, so every ping path moves in rollout 3c, together with the
/// checker, not in 3b with the rest. Each rule says its step: the monitor host's rules are all 3c; on the other hosts the
/// heartbeat ping path <c>/api/Health/Ping</c> is listed as its own 3c rule (longer than a blanket <c>/api</c>, so in 3b
/// it keeps the host's old backend and the blanket rule cannot take it), everything else is 3b.
/// </summary>
public class RolloutStepTests
{
    private static IReadOnlyList<AliasRule> Run(string host, string area, params string[] paths)
        => AliasTableGenerator.Generate(
            new IngressDefinition(host, area, paths.Select(p => new IngressPath(p)).ToList()),
            SnapshotFixture.All);

    [Theory]
    [InlineData("data")]
    [InlineData("localization")]
    [InlineData("logic")]
    public void A_blanket_api_host_holds_the_heartbeat_ping_path_for_3c(string area)
    {
        var rules = Run(area + ".example.com", area, "/api", "/ping");

        rules.Single(r => r.PathPrefix == "/api").Step.Should().Be("3b");
        rules.Single(r => r.PathPrefix == "/ping").Step.Should().Be("3b");
        var ping = rules.Should().ContainSingle(r => r.PathPrefix == "/api/Health/Ping").Subject;
        ping.Step.Should().Be("3c");
        // The Api's fallback sends it to monitor (logic serves its own copy, which writes to the same heartbeat store).
        ping.Target.Should().Be(area == "logic" ? "/api/logic/Health/Ping" : $"/api/{area}/Health/Ping");
    }

    [Fact]
    public void Every_rule_of_the_monitor_host_moves_in_3c()
    {
        var rules = Run("monitor.example.com", "monitor", "/api", "/health/databases", "/ping");

        rules.Should().NotBeEmpty().And.OnlyContain(r => r.Step == "3c");
        rules.Should().Contain(r => r.PathPrefix == "/api/Health/Ping");
    }

    [Fact]
    public void A_listed_ping_path_on_another_host_is_a_3c_rule()
    {
        var rules = Run("data.example.com", "data", "/api/Health/Ping", "/api/Log");

        rules.Single(r => r.PathPrefix == "/api/Health/Ping").Step.Should().Be("3c");
        rules.Single(r => r.PathPrefix == "/api/Log").Step.Should().Be("3b");
    }

    [Fact]
    public void The_written_table_says_the_step_of_each_rule()
    {
        var host = new IngressDefinition("data.example.com", "data", [new IngressPath("/api")]);

        var yaml = AliasTableWriter.ToYaml(host, AliasTableGenerator.Generate(host, SnapshotFixture.All));

        yaml.Should().Contain("step: 3b").And.Contain("step: 3c");
        yaml.Should().Contain("step 3c");
    }
}
