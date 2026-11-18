using FluentAssertions;

namespace DbScripts.Tests;

/// <summary>The EXPECTED_HOST check of both scripts: exact host match, port only for non-SRV URIs. It runs before connecting.</summary>
[Collection("Mongosh")]
public class HostGuardTests(MongoshFixture mongo)
{
    /// <summary>seed-root.js with its last line (<c>main();</c>) replaced: only the settings and the guard run.</summary>
    private ScriptResult Guard(string uri, string expectedHost)
    {
        var script = mongo.Variant("seed-root.js", text =>
        {
            text.TrimEnd().Should().EndWith("\nmain();");
            return text.TrimEnd()[..^"main();".Length] + "guardWrites(settings());\nprint('GUARD-OK');\n";
        });
        var env = new Dictionary<string, string> { ["ROOT_MONGO_URI"] = uri, ["SEED_FILE"] = "/work/unused.json" };
        return mongo.Run(script, "x", env, expectedHost: expectedHost);
    }

    [Fact]
    public void An_SRV_uri_matches_its_host_without_a_port()
    {
        var result = Guard("mongodb+srv://user:pw@cluster0.abc.mongodb.net/db?retryWrites=true", "cluster0.abc.mongodb.net");

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("GUARD-OK");
    }

    [Fact]
    public void An_SRV_uri_does_not_match_a_longer_host_with_the_same_prefix()
    {
        var result = Guard("mongodb+srv://user:pw@cluster0.abc.mongodb.net/db", "cluster0.abc.mongodb.net.evil");

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("EXPECTED_HOST").And.NotContain("pw");
    }

    [Fact]
    public void A_non_SRV_uri_matches_with_or_without_the_default_port_and_only_exactly()
    {
        Guard("mongodb://h1.example.net,h2.example.net:27018/db", "H1.example.net").ExitCode.Should().Be(0);
        Guard("mongodb://h1.example.net,h2.example.net:27018/db", "h1.example.net:27017").ExitCode.Should().Be(0);
        Guard("mongodb://h1.example.net,h2.example.net:27018/db", "h2.example.net:27018").ExitCode.Should().Be(0);
        Guard("mongodb://h1.example.net,h2.example.net:27018/db", "h2.example.net").ExitCode.Should().Be(1);
        Guard("mongodb://h1.example.net/db", "h1.example.net.evil").ExitCode.Should().Be(1);
    }

    [Theory]
    [InlineData("seed-root.js")]
    [InlineData("seed-tenant-permissions.js")]
    public void Both_scripts_refuse_a_host_that_is_not_in_the_connection_string_before_connecting(string script)
    {
        var env = new Dictionary<string, string>
        {
            ["ROOT_MONGO_URI"] = "mongodb+srv://user:secret-pw@cluster0.abc.mongodb.net/db",
            ["SEED_FILE"] = "/work/unused.json",
        };

        var result = mongo.Run(script, "x", env, expectedHost: "cluster0.abc.mongodb.net.evil");

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("EXPECTED_HOST").And.NotContain("secret-pw");
    }
}
