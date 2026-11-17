using Blocks.Extensions.DependencyInjection;
using Blocks.Extension.DependencyInjection;
using Blocks.Genesis;
using Storage.DomainService.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StorageDriver;
using Blocks.EurolmDriver;

namespace Drivers.Tests;

/// <summary>Each part of the driver registers from an empty collection plus the Genesis services the host provides.</summary>
public class DriverRegistrationTests
{
    [Theory]
    [InlineData("storage")]
    [InlineData("localization")]
    public void Part_registers(string part)
    {
        var services = HostServices();

        switch (part)
        {
            case "storage":
                services.RegisterBlocksStorageServices();
                break;
            case "localization":
                services.RegisterBlocksEurolmServices();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(part), part, null);
        }

        using var provider = Build(services);

        switch (part)
        {
            case "storage":
                provider.GetRequiredService<IStorageDriverService>().Should().NotBeNull();
                break;
            case "localization":
                provider.GetRequiredService<IEurolmDriverService>().Should().NotBeNull();
                break;
        }
    }

    [Fact]
    public void RegisterBlocksDriverServices_registers_every_part()
    {
        var services = HostServices();

        services.RegisterBlocksDriverServices();

        using var provider = Build(services);
        provider.GetRequiredService<IStorageDriverService>().Should().NotBeNull();
        provider.GetRequiredService<IEurolmDriverService>().Should().NotBeNull("the Localization part registers through RegisterBlocksDriverServices");
    }

    [Fact]
    public async Task Storage_lock_provider_defaults_to_an_in_process_lock()
    {
        var services = HostServices();
        services.RegisterBlocksStorageServices();

        using var provider = services.BuildServiceProvider();
        var locks = provider.GetRequiredService<IStorageLockProvider>();

        var first = await locks.TryAcquireAsync("file-1", TimeSpan.FromMinutes(1));
        first.Should().NotBeNull();
        (await locks.TryAcquireAsync("file-1", TimeSpan.FromMinutes(1))).Should().BeNull("the key is held");
        await first!.DisposeAsync();
        var again = await locks.TryAcquireAsync("file-1", TimeSpan.FromMinutes(1));
        again.Should().NotBeNull("released");
        await again!.DisposeAsync();
    }

    [Fact]
    public void Storage_lock_provider_can_be_replaced_by_the_host()
    {
        var replacement = Mock.Of<IStorageLockProvider>();
        var services = HostServices();
        services.AddSingleton(replacement);

        services.RegisterBlocksStorageServices();

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStorageLockProvider>().Should().BeSameAs(replacement);
    }

    private static ServiceProvider Build(IServiceCollection services) =>
        services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

    /// <summary>The Genesis services every host registers (cache, database context, secrets, tenants, messages).</summary>
    private static ServiceCollection HostServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IDbContextProvider>());
        services.AddSingleton(Mock.Of<ICacheClient>());
        services.AddSingleton(Mock.Of<IBlocksSecret>());
        services.AddSingleton(Mock.Of<ITenants>());
        services.AddSingleton(Mock.Of<IMessageClient>());
        services.AddSingleton(Mock.Of<IActionPublisher>());
        services.AddSingleton(new System.Diagnostics.ActivitySource("driver-registration-test"));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKeyValueStore();
        return services;
    }
}
