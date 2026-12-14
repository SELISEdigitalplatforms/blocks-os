using Blocks.Lmt.Utilities;
using FluentAssertions;
using static Shared.Tests.DataTransfer.DataTransferTestSupport;

namespace Shared.Tests.DataTransfer;

public class RedactionTests
{
    [Theory]
    [InlineData("User login failed for jane.doe@example.com on attempt 3")]
    [InlineData("Authorization header: Bearer abc123.def456-ghi_789")]
    [InlineData("token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U here")]
    [InlineData("{\"password\": \"hunter2\"}")]
    [InlineData("Server=x;User Id=a;Password=secret;")]
    [InlineData("Card on file: 4111 1111 1111 1111 expires soon")]
    [InlineData("nothing sensitive here")]
    [InlineData("")]
    public void RedactText_EqualsLogRedactor(string text)
    {
        Helper().RedactText(text).Should().Be(LogRedactor.Redact(text));
    }

    [Fact]
    public void RedactText_Null_IsEmpty()
    {
        Helper().RedactText(null).Should().BeEmpty();
    }
}
