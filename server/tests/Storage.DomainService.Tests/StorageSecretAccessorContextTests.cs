using System.Security.Claims;
using Blocks.Genesis;
using Blocks.Secrets;
using DomainService.Configuration;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Storage.DomainService.Tests
{
    /// <summary>
    /// The tenant a secret read runs in, under an API request. On dev, a new project's upload read the root tenant's
    /// platform secret in the project's own tenant (SecretNotFoundException, upload "configuration_not_found"),
    /// because an authenticated HTTP identity wins over a context set with ExecuteInContext.
    /// </summary>
    public sealed class StorageSecretAccessorContextTests
    {
        private const string _caller = "project-tenant";
        private const string _root = "root-tenant";

        [Fact]
        public async Task UnderAnHttpCallerOfAnotherTenant_TheReadRunsInTheGivenTenant_AndTheCallerIsBackAfterwards()
        {
            var seen = new List<string?>();
            var sut = Accessor(seen);
            await WithHttpCallerAsync(_caller, async () =>
            {
                BlocksContext.GetContext()!.TenantId.Should().Be(_caller, "precondition: the HTTP identity is the ambient context");

                var value = await Task.Run(() => sut.ExecuteAsync(_root, s => s.GetValueAsync("root-secret"))).ConfigureAwait(false);

                value.Should().Be("value");
                seen.Should().Equal(_root);
                BlocksContext.GetContext()!.TenantId.Should().Be(_caller);
            });
        }

        [Fact]
        public async Task UnderAnHttpCallerOfTheSameTenant_TheReadRunsInThatTenant()
        {
            var seen = new List<string?>();
            var sut = Accessor(seen);
            await WithHttpCallerAsync(_caller, async () =>
            {
                await sut.ExecuteAsync(_caller, s => s.GetValueAsync("own-secret")).ConfigureAwait(false);

                seen.Should().Equal(_caller);
            });
        }

        [Fact]
        public async Task WithoutAnHttpCaller_TheReadRunsInTheGivenTenant()
        {
            var seen = new List<string?>();
            var sut = Accessor(seen);

            await sut.ExecuteAsync(_root, s => s.GetValueAsync("root-secret"));

            seen.Should().Equal(_root);
        }

        [Fact]
        public async Task AFailedCrossTenantRead_StillPutsTheCallerBack()
        {
            var secrets = new Mock<ISecretService>();
            secrets.Setup(s => s.GetValueAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("boom"));
            var sut = Accessor(secrets.Object);
            await WithHttpCallerAsync(_caller, async () =>
            {
                var read = () => sut.ExecuteAsync(_root, s => s.GetValueAsync("root-secret"));

                await read.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(false);
                BlocksContext.GetContext()!.TenantId.Should().Be(_caller);
            });
        }

        private static StorageSecretAccessor Accessor(List<string?> seen)
        {
            var secrets = new Mock<ISecretService>();
            secrets.Setup(s => s.GetValueAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    seen.Add(BlocksContext.GetContext()?.TenantId);
                    return "value";
                });
            return Accessor(secrets.Object);
        }

        private static StorageSecretAccessor Accessor(ISecretService secrets)
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => secrets);
            return new StorageSecretAccessor(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());
        }

        private static async Task WithHttpCallerAsync(string tenantId, Func<Task> body)
        {
            var previousAccessor = BlocksHttpContextAccessor.Instance;
            var accessor = new HttpContextAccessor();
            BlocksHttpContextAccessor.Instance = accessor;
            try
            {
                accessor.HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim("tenant_id", tenantId), new Claim("user_id", "caller-user"), new Claim("sub", "caller-user") },
                        "Bearer")),
                };
                await body().ConfigureAwait(false);
            }
            finally
            {
                accessor.HttpContext = null;
                BlocksHttpContextAccessor.Instance = previousAccessor;
                BlocksContext.SetContext(null!, false);
            }
        }
    }
}
