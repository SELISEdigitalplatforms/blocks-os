using FluentAssertions;
using Localization.DomainService.Shared.Utilities;
using Xunit;

namespace Localization.DomainService.Tests.Shared
{
    /// <summary>Request-derived values lose their line breaks before they are logged; nothing else changes.</summary>
    public class LogSafeTests
    {
        [Theory]
        [InlineData("module-1", "module-1")]
        [InlineData("module-1\r\nFAKE entry", "module-1FAKE entry")]
        [InlineData("a\tb c-1", "a\tb c-1")]
        [InlineData("", "")]
        [InlineData(null, null)]
        public void Value_RemovesOnlyLineBreaks(string? input, string? expected) =>
            LogSafe.Value(input).Should().Be(expected);
    }
}
