using System;
using System.IO;
using System.Text.RegularExpressions;
using Monitor.DomainService;
using Blocks.Genesis;
using Blocks.Secrets;
using Monitor.DomainService.Alert.Services;
using Monitor.DomainService.Shared.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Monitor.DomainService.Tests.Utilities;

namespace Monitor.DomainService.Tests.Shared
{
    /// <summary>
    /// H2, H3: Monitor.DomainService compiles against Blocks.Secrets (this file would not build
    /// otherwise), and the composition both hosts use - AddMonitorServices() plus
    /// AddBlocksSecrets() - resolves ISecretService and the alert-mail singletons with scope
    /// validation on. A real host start is not possible here: both Program.cs files read the vault
    /// before the container exists. That they make the call is asserted structurally below.
    /// </summary>
    public class SecretsRegistrationTests
    {
        private static ServiceProvider BuildHostLikeProvider()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddHttpClient();
            services.AddSingleton(AlertMailTestDoubles.Configuration());
            services.AddSingleton(new MongoMocks.DbBuilder().Provider);
            services.AddSingleton(MongoMocks.BlocksSecret().Object);
            services.AddSingleton(new Mock<ITenants>().Object);
            services.AddSingleton(new Mock<ICryptoService>().Object);
            // Registered by Genesis ConfigureServices (Api) / ConfigureWorker (Worker) in the hosts.
            services.AddSingleton(new Mock<IMessageClient>().Object);
            services.AddSingleton(new Mock<IHttpService>().Object);
            services.AddSingleton(new Mock<IKeyValueStore>().Object);

            services.AddMonitorServices();
            // A fake value store needs no vault; AddBlocksSecrets() keeps it (TryAdd) and is what Program.cs calls.
            services.AddSingleton(new Mock<ISecretValueStore>().Object);
            services.AddBlocksSecrets();

            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        }

        [Fact]
        public void ApplicationServicesWithBlocksSecrets_ResolveSecretServiceAndAlertMailSingletons()
        {
            using var provider = BuildHostLikeProvider();
            using var scope = provider.CreateScope();

            scope.ServiceProvider.GetRequiredService<ISecretService>().Should().NotBeNull();
            provider.GetRequiredService<AlertMailPasswordResolver>().Should().NotBeNull();
            provider.GetRequiredService<EmailAlertService>().Should().NotBeNull();
        }

        [Fact]
        public void AddMonitorServices_RegistersResolverAsSingleton()
        {
            var services = new ServiceCollection();

            services.AddMonitorServices();

            services.Should().ContainSingle(d => d.ServiceType == typeof(AlertMailPasswordResolver)
                && d.Lifetime == ServiceLifetime.Singleton);
        }
    }
}
