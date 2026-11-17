using DataGateway.DomainService.Entities;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace DataGateway.DomainService.Tests;

/// <summary>
/// CloudBuildSecret reports through an <see cref="ILogger"/>, not the console, and never logs a secret value or an
/// exception message (a conversion error can quote the value).
/// </summary>
public class CloudBuildSecretLoggingTests
{
    private sealed class Target
    {
        public string? ReadOnlyValue { get; }
    }

    private static List<(LogLevel Level, string Message, Exception? Exception)> Capture(Mock<ILogger> logger)
    {
        var entries = new List<(LogLevel, string, Exception?)>();
        logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        logger.Setup(l => l.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(new InvocationAction(i =>
            {
                var formatter = i.Arguments[4];
                var message = (string)formatter.GetType().GetMethod("Invoke")!.Invoke(formatter, [i.Arguments[2], i.Arguments[3]])!;
                entries.Add(((LogLevel)i.Arguments[0], message, (Exception?)i.Arguments[3]));
            }));
        return entries;
    }

    [Fact]
    public void A_failed_conversion_is_a_warning_without_the_value_or_the_exception_message()
    {
        var logger = new Mock<ILogger>();
        var entries = Capture(logger);
        var console = new StringWriter();
        var previous = Console.Out;
        Console.SetOut(console);
        try
        {
            CloudBuildSecret.ConvertValue("s3cr3t-value", typeof(int), logger.Object).Should().Be("s3cr3t-value");
        }
        finally
        {
            Console.SetOut(previous);
        }

        console.ToString().Should().NotContain("s3cr3t-value");
        entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
        entries.Should().OnlyContain(e => !e.Message.Contains("s3cr3t-value") && e.Exception == null);
        entries[0].Message.Should().Contain("Int32");
    }

    [Fact]
    public void A_missing_or_read_only_property_is_a_warning_through_the_logger()
    {
        var logger = new Mock<ILogger>();
        var entries = Capture(logger);

        CloudBuildSecret.UpdateProperty(new Target(), nameof(Target.ReadOnlyValue), "s3cr3t-value", logger.Object);

        entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(nameof(Target.ReadOnlyValue)));
        entries.Should().OnlyContain(e => !e.Message.Contains("s3cr3t-value"));
    }
}
