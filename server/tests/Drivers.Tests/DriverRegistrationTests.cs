using Blocks.Extensions.DependencyInjection;
using Blocks.Extension.DependencyInjection;
using Blocks.Genesis;
using Storage.DomainService.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monitor.DomainService.Health;
using Moq;
using ObservabilityDriver;
using StorageDriver;
using Blocks.EurolmDriver;

namespace Drivers.Tests;

/// <summary>Each part of the driver registers from an empty collection plus the Genesis services the host provides.</summary>
public class DriverRegistrationTests
{
    [Theory]
    [InlineData("storage")]
    [InlineData("localization")]
    [InlineData("monitor")]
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
            case "monitor":
                services.RegisterBlocksObservabilityServices();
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
            case "monitor":
                using (var scope = provider.CreateScope())
                {
                    scope.ServiceProvider.GetRequiredService<IObservabilityDriverService>().Should().NotBeNull();
                }

                break;
        }

        // A driver runs inside someone else's process: it must never start background work there (design 9.2).
        services.Should().NotContain(d => d.ServiceType == typeof(IHostedService), "the {0} part must add no hosted service", part);
    }

    [Fact]
    public void Monitor_heartbeat_store_defaults_to_in_memory_and_can_be_replaced_by_the_host()
    {
        var services = HostServices();
        services.RegisterBlocksObservabilityServices();
        using (var provider = services.BuildServiceProvider())
        {
            provider.GetRequiredService<IHeartbeatStore>().Should().BeOfType<InMemoryHeartbeatStore>();
        }

        var replacement = Mock.Of<IHeartbeatStore>();
        var hosted = HostServices();
        hosted.AddSingleton(replacement);
        hosted.RegisterBlocksObservabilityServices();
        using var replaced = hosted.BuildServiceProvider();
        replaced.GetRequiredService<IHeartbeatStore>().Should().BeSameAs(replacement);
    }

    [Fact]
    public void The_umbrella_holds_only_RegisterBlocksDriverServices_and_each_part_keeps_its_old_assembly()
    {
        var umbrella = typeof(DriverServiceExtension).Assembly;
        umbrella.GetName().Name.Should().Be("Blocks.Driver");
        umbrella.GetExportedTypes().Should().Equal(typeof(DriverServiceExtension));
        umbrella.GetReferencedAssemblies().Select(a => a.Name).Should().Contain(["Storage.Driver", "Eurolm.Driver", "Observability.Driver"],
            "the parts are called directly, not found by reflection");
        typeof(IStorageDriverService).Assembly.GetName().Name.Should().Be("Storage.Driver");
        typeof(IEurolmDriverService).Assembly.GetName().Name.Should().Be("Eurolm.Driver");
        typeof(IObservabilityDriverService).Assembly.GetName().Name.Should().Be("Observability.Driver");
    }

    [Fact]
    public void RegisterBlocksDriverServices_registers_every_part()
    {
        var services = HostServices();

        services.RegisterBlocksDriverServices();

        using var provider = Build(services);
        provider.GetRequiredService<IStorageDriverService>().Should().NotBeNull();
        provider.GetRequiredService<IEurolmDriverService>().Should().NotBeNull("the Localization part registers through RegisterBlocksDriverServices");
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IObservabilityDriverService>().Should().NotBeNull();
        services.Should().NotContain(d => d.ServiceType == typeof(IHostedService));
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

    /// <summary>The Genesis services every host registers (cache, database context, secrets, tenants, messages, http).</summary>
    private static ServiceCollection HostServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new Mock<IDbContextProvider> { DefaultValue = DefaultValue.Mock }.Object);
        services.AddSingleton(Mock.Of<ICacheClient>());
        services.AddSingleton(Mock.Of<IBlocksSecret>());
        services.AddSingleton(Mock.Of<ITenants>());
        services.AddSingleton(Mock.Of<IMessageClient>());
        services.AddSingleton(Mock.Of<IActionPublisher>());
        services.AddSingleton(Mock.Of<IHttpService>());
        services.AddSingleton(Mock.Of<ICryptoService>());
        services.AddHttpClient();
        services.AddSingleton(new System.Diagnostics.ActivitySource("driver-registration-test"));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKeyValueStore();
        return services;
    }
}
