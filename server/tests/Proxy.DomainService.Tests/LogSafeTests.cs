using FluentAssertions;
using Proxy.DomainService.Utils;
using Xunit;

namespace Proxy.DomainService.Tests
{
    /// <summary>Request-derived values lose their line breaks before they are logged; nothing else changes.</summary>
    public class LogSafeTests
    {
        [Theory]
        [InlineData("proxy-1", "proxy-1")]
        [InlineData("proxy-1\r\nFAKE entry", "proxy-1FAKE entry")]
        [InlineData("api.example.com:8443", "api.example.com:8443")]
        [InlineData("", "")]
        [InlineData(null, null)]
        public void Value_RemovesOnlyLineBreaks(string? input, string? expected) =>
            LogSafe.Value(input).Should().Be(expected);
    }
}
