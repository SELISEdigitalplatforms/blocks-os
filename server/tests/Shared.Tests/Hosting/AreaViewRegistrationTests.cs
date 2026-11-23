using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Shared.Tests.Hosting;

public class AreaViewRegistrationTests
{
    public interface IReader { string? Value { get; } }

    public sealed class Reader(IConfiguration configuration) : IReader
    {
        public string? Value => configuration["Key"];
    }

    public sealed class Plain : IReader
    {
        public string? Value => null;
    }

    public sealed class Message { }

    public sealed class MessageConsumer(IConfiguration configuration) : IConsumer<Message>
    {
        public string? Value => configuration["Key"];
        public Task Consume(Message context) => Task.CompletedTask;
    }

    private static IConfiguration Config(string value) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Key"] = value }).Build();

    [Fact]
    public void AddWithAreaView_gives_IConfiguration_readers_the_area_view()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Config("root"));

        services.AddWithAreaView(Config("area"), s =>
        {
            s.AddSingleton<IReader, Reader>();
            s.AddSingleton<Plain>();
        });

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IReader>().Value.Should().Be("area");
        provider.GetRequiredService<Plain>().Should().NotBeNull();
    }

    [Fact]
    public void AddWithAreaView_keeps_consumers_as_type_registrations()
    {
        var services = new ServiceCollection();

        services.AddWithAreaView(Config("area"), s => s.AddSingleton<IConsumer<Message>, MessageConsumer>());

        var descriptor = services.Single(d => d.ServiceType == typeof(IConsumer<Message>));
        descriptor.ImplementationType.Should().Be(typeof(MessageConsumer));
    }
}
