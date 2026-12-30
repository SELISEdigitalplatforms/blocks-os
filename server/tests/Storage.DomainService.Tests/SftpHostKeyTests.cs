using Blocks.Genesis.Entities.Data;
using DomainService.Configuration;
using FluentAssertions;
using MongoDB.Bson;

namespace Storage.DomainService.Tests;

/// <summary>The host key fingerprints an SFTP configuration expects, and how they reach the SFTP provider.</summary>
public class SftpHostKeyTests
{
    // Base64 of 32 bytes, without padding, as SSH.NET reports a host key's SHA-256.
    private const string Key = "nThbg6kXUpJWGl7E1IGOCspRomTxdCARLviKw6E5SY8";
    private const string OtherKey = "p2QAMXNIC1TJYWeIOttrVc98/R1BUFWu3/LiyKgUfQM";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Without_a_configured_fingerprint_every_server_is_accepted_as_before(string? expected) =>
        SftpHostKey.IsTrusted(expected, Key).Should().BeTrue();

    [Theory]
    [InlineData("SHA256:" + Key)]
    [InlineData("SHA256:" + Key + "=")]
    [InlineData("SHA256:" + OtherKey + ", SHA256:" + Key)]
    [InlineData("SHA256:" + OtherKey + ",\nSHA256:" + Key + " ")]
    public void A_listed_key_is_accepted(string expected) => SftpHostKey.IsTrusted(expected, Key).Should().BeTrue();

    [Theory]
    [InlineData("SHA256:" + OtherKey, Key)]
    [InlineData("SHA256:" + Key, "")]
    [InlineData("SHA256:" + Key, null)]
    [InlineData("SHA256:", "")]
    [InlineData(",", Key)]
    [InlineData("not a fingerprint", Key)]
    public void Any_other_key_is_refused(string expected, string? presented) =>
        SftpHostKey.IsTrusted(expected, presented).Should().BeFalse();

    [Fact]
    public void Fingerprints_differ_by_case() =>
        SftpHostKey.IsTrusted("SHA256:" + Key.ToLowerInvariant(), Key).Should().BeFalse();

    [Fact]
    public void The_stored_fingerprint_reaches_the_configuration_a_provider_gets()
    {
        StorageConfiguration configuration = new StorageSettings { Name = "Files", Host = "sftp.example.com", HostKeyFingerprint = "SHA256:" + Key }.ToConfiguration();

        configuration.Should().BeOfType<ResolvedStorageConfiguration>().Which.HostKeyFingerprint.Should().Be("SHA256:" + Key);
        configuration.Host.Should().Be("sftp.example.com");
    }

    [Fact]
    public void A_configuration_without_a_fingerprint_is_stored_without_the_field() =>
        new StorageSettings { Name = "Files" }.ToBsonDocument().Contains(nameof(StorageSettings.HostKeyFingerprint)).Should().BeFalse();
}
