using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.Services;
using Functions.DomainService.Utils;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Functions.DomainService.Tests.Utils
{
    /// <summary>
    /// The in-process resolver is the default (Logic runs inside the OS process): config-status with a secret name
    /// must not fail with "Functions:BlocksOsBaseUrl is not configured" (500) when nobody asked for HTTP.
    /// </summary>
    public sealed class FunctionSecretResolverChoiceTests
    {
        private static IConfiguration Config(params (string Key, string Value)[] values)
            => new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

        [Fact]
        public void NothingSet_UsesTheInProcessResolver()
        {
            var services = new ServiceCollection();
            services.AddSingleton(Mock.Of<ITenants>());
            services.AddLogging();

            var resolver = FunctionSecretResolverChoice.Create(services.BuildServiceProvider(), Config());

            resolver.Should().BeOfType<NugetSecretResolver>();
        }

        [Theory]
        [InlineData("http", null, true)]
        [InlineData(null, "https://os.example", true)]
        [InlineData("nuget", "https://os.example", false)]
        [InlineData("nuget", null, false)]
        public void Http_OnlyWhenAskedFor(string? resolver, string? baseUrl, bool http)
        {
            var values = new List<(string, string)>();
            if (resolver is not null) values.Add((FunctionSecretResolverChoice.ResolverKey, resolver));
            if (baseUrl is not null) values.Add((FunctionSecretResolverChoice.BaseUrlKey, baseUrl));

            FunctionSecretResolverChoice.UseHttp(Config([.. values])).Should().Be(http);
        }
    }
}
