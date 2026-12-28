using FluentAssertions;
using Scheduler.DomainService.Utils;
using Xunit;

namespace Scheduler.DomainService.Tests
{
    public class LogValueTests
    {
        [Theory]
        [InlineData("schedule-1", "schedule-1")]
        [InlineData("schedule-1\r\nforged line", "schedule-1forged line")]
        [InlineData("a\nb\rc", "abc")]
        [InlineData(null, "")]
        public void Clean_RemovesLineBreaksOnly(string? value, string expected)
        {
            LogValue.Clean(value).Should().Be(expected);
        }
    }
}
