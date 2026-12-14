using Blocks.DataTransfer;
using Blocks.Genesis;
using Blocks.Secrets;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Shared.Tests.DataTransfer;

public class DataTransferOptionsTests
{
    private static ServiceProvider Build(Dictionary<string, string?>? settings = null, bool twice = false)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddScoped(_ => Mock.Of<ISecretService>());
        services.AddSingleton(Mock.Of<ITenants>());
        services.AddDataTransfer(configuration);
        if (twice) services.AddDataTransfer(configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    [Fact]
    public void Defaults_WhenNothingIsConfigured()
    {
        using var provider = Build();

        var options = provider.GetRequiredService<IOptions<DataTransferOptions>>().Value;

        options.MaxImportFileBytes.Should().Be(5242880);
        options.MaxImportItems.Should().Be(200);
    }

    [Fact]
    public void ConfiguredValues_AreUsed()
    {
        using var provider = Build(new()
        {
            ["DataTransfer:MaxImportFileBytes"] = "1024",
            ["DataTransfer:MaxImportItems"] = "7",
        });

        using var scope = provider.CreateScope();
        var helper = scope.ServiceProvider.GetRequiredService<IDataTransferHelper>();

        helper.Limits.MaxImportFileBytes.Should().Be(1024);
        helper.Limits.MaxImportItems.Should().Be(7);
    }

    [Theory]
    [InlineData("DataTransfer:MaxImportFileBytes", "0")]
    [InlineData("DataTransfer:MaxImportFileBytes", "-1")]
    [InlineData("DataTransfer:MaxImportItems", "0")]
    [InlineData("DataTransfer:MaxImportItems", "-5")]
    public void ZeroOrNegative_IsRefused(string key, string value)
    {
        using var provider = Build(new() { [key] = value });

        var act = () => provider.GetRequiredService<IOptions<DataTransferOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage($"*{key}*");
    }

    [Fact]
    public void ValidateOnStart_IsRegistered()
    {
        using var provider = Build(new() { ["DataTransfer:MaxImportItems"] = "0" });

        var validators = provider.GetServices<IStartupValidator>().ToList();

        validators.Should().NotBeEmpty();
        var act = () => validators.ForEach(v => v.Validate());
        act.Should().Throw<OptionsValidationException>();
    }

    [Fact]
    public void AddDataTransfer_Twice_IsHarmless_AndTheHelperResolvesFromAScope()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        services.AddDataTransfer(configuration);
        services.AddDataTransfer(configuration);
        services.Count(d => d.ServiceType == typeof(IDataTransferHelper)).Should().Be(1);
        services.Count(d => d.ServiceType == typeof(TimeProvider)).Should().Be(1);

        using var provider = Build(twice: true);
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IDataTransferHelper>().Should().BeOfType<DataTransferHelper>();
    }
}
