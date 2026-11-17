using System.Text.Json;
using FluentAssertions;

namespace EnvSetup.Tests;

/// <summary>The EXPECTED_HOST check of lib.js guardWrites: exact host match, port only for non-SRV URIs.</summary>
[Collection("Mongosh")]
public class HostGuardTests(MongoshFixture mongo)
{
    private ScriptResult Guard(string uri, string expectedHost)
    {
        var script = "const lib = require('/work/tools/env-setup/lib.js');\n"
            + "lib.guardWrites({ name: 'x', apply: true, expected: 'x', expectedHost: " + JsonSerializer.Serialize(expectedHost)
            + ", rootUri: " + JsonSerializer.Serialize(uri) + " });\nprint('GUARD-OK');";
        var remote = mongo.PutFile(script);
        return mongo.Run("../" + Path.GetFileName(remote), "x");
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
        result.Output.Should().Contain("EXPECTED_HOST");
    }

    [Fact]
    public void A_non_SRV_uri_still_matches_with_or_without_the_default_port_and_only_exactly()
    {
        Guard("mongodb://h1.example.net,h2.example.net:27018/db", "H1.example.net").ExitCode.Should().Be(0);
        Guard("mongodb://h1.example.net,h2.example.net:27018/db", "h1.example.net:27017").ExitCode.Should().Be(0);
        Guard("mongodb://h1.example.net,h2.example.net:27018/db", "h2.example.net:27018").ExitCode.Should().Be(0);
        Guard("mongodb://h1.example.net,h2.example.net:27018/db", "h2.example.net").ExitCode.Should().Be(1);
        Guard("mongodb://h1.example.net/db", "h1.example.net.evil").ExitCode.Should().Be(1);
    }
}
