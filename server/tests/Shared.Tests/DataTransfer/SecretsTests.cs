using System.Text.Json.Nodes;
using Blocks.Secrets;
using FluentAssertions;
using Moq;
using static Shared.Tests.DataTransfer.DataTransferTestSupport;

namespace Shared.Tests.DataTransfer;

public class SecretsTests
{
    // ---- Example 6 ----

    [Fact]
    public void FindSecretNames_Text_DistinctInFirstSeenOrder()
    {
        Helper().FindSecretNames("Bearer {{$VAR.api-key}} {{$VAR.api-key}} {{$VAR.b}}").Should().Equal("api-key", "b");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{{$VAR.}} {{$var.x}} {{$VAR.a b}}")]
    public void FindSecretNames_Text_NoValidReference(string? text)
    {
        Helper().FindSecretNames(text).Should().BeEmpty();
    }

    [Fact]
    public void FindSecretNames_Text_AcceptsTheWholeGrammar()
    {
        Helper().FindSecretNames("{{$VAR.A-z_0.9:x}}").Should().Equal("A-z_0.9:x");
    }

    [Fact]
    public void FindSecretNames_Json_ScansStringValuesOnly_DepthFirstInDocumentOrder()
    {
        var node = JsonNode.Parse("""
            {
              "{{$VAR.propname}}": "{{$VAR.first}}",
              "nested": { "a": ["{{$VAR.second}}", 5, { "b": "x {{$VAR.third}} {{$VAR.first}}" }] },
              "after": "{{$VAR.fourth}}",
              "num": 3, "flag": true, "none": null
            }
            """);

        Helper().FindSecretNames(node).Should().Equal("first", "second", "third", "fourth");
    }

    [Fact]
    public void FindSecretNames_Json_Null_IsEmpty()
    {
        Helper().FindSecretNames((JsonNode?)null).Should().BeEmpty();
    }

    [Fact]
    public void MaskUrlCredentials_Example6()
    {
        var result = Helper().MaskUrlCredentials("https://u:p@h/x?api_key=123&q=1&token={{$VAR.t}}", out var masked);

        result.Should().Be("https://u:***@h/x?api_key=***&q=1&token={{$VAR.t}}");
        masked.Should().BeTrue();
    }

    [Theory]
    [InlineData("https://h/x?q=%20a+b&page=2#frag", "https://h/x?q=%20a+b&page=2#frag", false)]
    [InlineData("https://h/x?Access_Token=a%2Fb&x=%41#top", "https://h/x?Access_Token=***&x=%41#top", true)]
    [InlineData("https://user@h/x", "https://user@h/x", false)]
    [InlineData("https://u:***@h/x", "https://u:***@h/x", false)]
    [InlineData("https://h/x?api_key=***", "https://h/x?api_key=***", false)]
    [InlineData("/relative/path?secret=abc&q=1", "/relative/path?secret=***&q=1", true)]
    [InlineData("h/x?sig=1", "h/x?sig=***", true)]
    [InlineData("ftp://u:p%40ss@host:21/a?b=1", "ftp://u:***@host:21/a?b=1", true)]
    [InlineData("https://h/a@b?q=1", "https://h/a@b?q=1", false)]
    [InlineData("https://h/x?flag&=v&token=", "https://h/x?flag&=v&token=***", true)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "URL text is the input under test.")]
    public void MaskUrlCredentials_KeepsEverythingElseByteForByte(string url, string expected, bool expectedMasked)
    {
        Helper().MaskUrlCredentials(url, out var masked).Should().Be(expected);
        masked.Should().Be(expectedMasked);
    }

    [Fact]
    public void MaskUrlCredentials_Null_IsEmpty()
    {
        Helper().MaskUrlCredentials(null, out var masked).Should().BeEmpty();
        masked.Should().BeFalse();
    }

    [Theory]
    [InlineData("Authorization", "Bearer abc", "***")]
    [InlineData("Authorization", "Bearer {{$VAR.t}}", "Bearer {{$VAR.t}}")]
    [InlineData("x-api-key", "", "***")]
    [InlineData("Content-Type", "application/json", "application/json")]
    [InlineData(null, "abc", "abc")]
    [InlineData("password", null, null)]
    public void MaskValue(string? key, string? value, string? expected)
    {
        Helper().MaskValue(key, value).Should().Be(expected);
    }

    [Theory]
    [InlineData("x-api-key", true)]
    [InlineData("SIG", true)]
    [InlineData("signal", false)]
    [InlineData("Set-Cookie", true)]
    [InlineData("client_secret", true)]
    [InlineData("jwt", true)]
    [InlineData("Accept", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSensitiveKey(string? key, bool expected)
    {
        Helper().IsSensitiveKey(key).Should().Be(expected);
    }

    [Theory]
    [InlineData("***", true)]
    [InlineData("__REDACTED__", true)]
    [InlineData("****", false)]
    [InlineData("***REDACTED***", false)]
    [InlineData(null, false)]
    public void IsMasked(string? value, bool expected)
    {
        Helper().IsMasked(value).Should().Be(expected);
    }

    [Theory]
    [InlineData("x-api-key", "abc123", true)]
    [InlineData("x-api-key", "***", false)]
    [InlineData("x-api-key", "__REDACTED__", false)]
    [InlineData("x-api-key", "{{$VAR.k}}", false)]
    [InlineData("x-api-key", "", false)]
    [InlineData("Accept", "abc123", false)]
    public void LooksLikeLiteralCredential(string key, string value, bool expected)
    {
        Helper().LooksLikeLiteralCredential(key, value).Should().Be(expected);
    }

    // ---- CheckSecretNamesAsync ----

    private static SecretResult Secret(string id, string name) => new() { SecretId = id, Name = name };

    [Fact]
    public async Task CheckSecretNames_MissingAndDuplicates_ExactNamesAcrossPagesAsync()
    {
        var secrets = new Mock<ISecretService>();
        // "api" matches by search on two pages; the exact name is only on page 2.
        secrets.Setup(s => s.FindAsync(It.Is<SecretFilter>(f => f.Search == "api" && f.PageNumber == 1), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretListResult { Data = Enumerable.Range(0, 50).Select(i => Secret($"x{i}", $"api-{i}")).ToList(), TotalCount = 51 });
        secrets.Setup(s => s.FindAsync(It.Is<SecretFilter>(f => f.Search == "api" && f.PageNumber == 2), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretListResult { Data = [Secret("id-api", "api")], TotalCount = 51 });
        secrets.Setup(s => s.FindAsync(It.Is<SecretFilter>(f => f.Search == "dup"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretListResult { Data = [Secret("d1", "dup"), Secret("d2", "dup"), Secret("d3", "DUP")], TotalCount = 3 });
        secrets.Setup(s => s.FindAsync(It.Is<SecretFilter>(f => f.Search == "gone"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretListResult { Data = [Secret("g1", "gone-too")], TotalCount = 1 });

        var check = await Helper(secrets: secrets.Object).CheckSecretNamesAsync(["api", "dup", "gone", "api", ""], CancellationToken.None);

        check.Unavailable.Should().BeFalse();
        check.Missing.Should().Equal("gone");
        check.Duplicates.Should().Equal("dup");
        secrets.Verify(s => s.FindAsync(It.Is<SecretFilter>(f => f.Search == "api"), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task CheckSecretNames_NoNames_DoesNotCallTheStoreAsync()
    {
        var secrets = new Mock<ISecretService>(MockBehavior.Strict);

        var check = await Helper(secrets: secrets.Object).CheckSecretNamesAsync([], CancellationToken.None);

        check.Missing.Should().BeEmpty();
        check.Unavailable.Should().BeFalse();
    }

    [Fact]
    public async Task CheckSecretNames_LookupFailure_IsUnavailable_AndDoesNotThrowAsync()
    {
        var secrets = new Mock<ISecretService>();
        secrets.Setup(s => s.FindAsync(It.IsAny<SecretFilter>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("vault down"));

        var check = await Helper(secrets: secrets.Object).CheckSecretNamesAsync(["a", "b"], CancellationToken.None);

        check.Unavailable.Should().BeTrue();
        check.Missing.Should().BeEmpty();
        check.Duplicates.Should().BeEmpty();
    }

    [Fact]
    public async Task CheckSecretNames_Cancellation_IsNotSwallowedAsync()
    {
        var secrets = new Mock<ISecretService>();
        secrets.Setup(s => s.FindAsync(It.IsAny<SecretFilter>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        var act = () => Helper(secrets: secrets.Object).CheckSecretNamesAsync(["a"], CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
