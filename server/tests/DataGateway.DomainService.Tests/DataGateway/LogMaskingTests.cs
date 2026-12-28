using DataGateway.DomainService.Helpers;
using FluentAssertions;

namespace DataGateway.DomainService.Tests;

public class LogMaskingTests
{
    [Theory]
    [InlineData("johne.doe@gmail.com", "joh*******@gmail.com")]
    [InlineData("  johne.doe@gmail.com ", "joh*******@gmail.com")]
    [InlineData("jo@example.com", "j*******@example.com")]
    [InlineData("j@example.com", "*******@example.com")]
    public void MaskAddress_KeepsTheStartOfTheAddressAndTheDomain(string email, string expected)
    {
        LogMasking.MaskAddress(email).Should().Be(expected);
    }

    [Fact]
    public void MaskAddress_DoesNotRevealTheLengthOfTheAddress()
    {
        LogMasking.MaskAddress("johnathan.doe@gmail.com").Should().Be(LogMasking.MaskAddress("johnny@gmail.com"));
    }

    [Theory]
    [InlineData("not-an-email", "not*******")]
    [InlineData("someone@", "som*******")]
    [InlineData("@example.com", "@ex*******")]
    public void MaskAddress_MasksAValueThatIsNotAnAddressAsText(string value, string expected)
    {
        LogMasking.MaskAddress(value).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MaskAddress_ReturnsEmptyForNoValue(string? value)
    {
        LogMasking.MaskAddress(value).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Kazi Lakit", "Kaz*******")]
    [InlineData("Kazi", "K*******")]
    [InlineData("K", "*******")]
    public void MaskText_KeepsOnlyTheStart(string value, string expected)
    {
        LogMasking.MaskText(value).Should().Be(expected);
    }

    [Theory]
    [InlineData("tenant-1", "tenant-1")]
    [InlineData("a\r\nINFO forged", "a__INFO forged")]
    [InlineData("a\nb\rc", "a_b_c")]
    [InlineData("a\u2028b\u0085c", "a_b_c")]
    [InlineData(null, "")]
    public void OneLine_ReplacesLineBreaksSoAValueCannotStartAForgedLogLine(string? value, string expected)
    {
        LogMasking.OneLine(value).Should().Be(expected);
    }
}
