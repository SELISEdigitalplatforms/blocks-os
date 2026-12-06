using System.Security.Cryptography;
using System.Text.Json;
using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>OS's public key set in the Blocks Redis (fnsys:os-jwks), which the blocks-functions service reads to check OS tokens.</summary>
    public sealed class OsJwksPublisherTests(RunGrantRedisFixture redis) : IClassFixture<RunGrantRedisFixture>
    {
        private IDatabase Db => redis.Redis.GetDatabase();

        private static OsServiceTokenIssuer Issuer(string pem)
            => new(Options.Create(new FunctionAppOptions { Service = new FunctionAppOptions.ServiceOptions { SigningKeyPem = pem } }));

        private static OsJwksPublisher Publisher(IOsServiceTokenIssuer issuer, IDatabase database, string pem)
        {
            var cache = new Mock<ICacheClient>();
            cache.Setup(c => c.CacheDatabase()).Returns(database);
            return new OsJwksPublisher(issuer, cache.Object,
                Options.Create(new FunctionAppOptions { Service = new FunctionAppOptions.ServiceOptions { SigningKeyPem = pem } }), NullLogger<OsJwksPublisher>.Instance);
        }

        [Fact]
        public async Task PublicKeyIsWritten_WithoutAnyPrivatePart_AndOnlyWhenItChanged()
        {
            await Db.KeyDeleteAsync(OsJwksPublisher.Key);
            using var rsa = RSA.Create(2048);
            var pem = rsa.ExportPkcs8PrivateKeyPem();
            using var issuer = Issuer(pem);
            var publisher = Publisher(issuer, Db, pem);

            (await publisher.PublishAsync()).Should().BeTrue();
            (await publisher.PublishAsync()).Should().BeFalse("the same key set is not written again");

            using var json = JsonDocument.Parse((string)(await Db.StringGetAsync(OsJwksPublisher.Key))!);
            var key = json.RootElement.GetProperty("keys").EnumerateArray().Single();
            key.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("kty", "use", "alg", "kid", "n", "e");
            key.GetProperty("kid").GetString().Should().Be(issuer.Jwks().Keys.Single().Kid);
        }

        [Fact]
        public async Task ALostOrChangedValue_IsWrittenAgain()
        {
            using var rsa = RSA.Create(2048);
            var pem = rsa.ExportPkcs8PrivateKeyPem();
            using var issuer = Issuer(pem);
            var publisher = Publisher(issuer, Db, pem);
            await publisher.PublishAsync();

            await Db.StringSetAsync(OsJwksPublisher.Key, "{}");

            (await publisher.PublishAsync()).Should().BeTrue();
        }

        [Fact]
        public async Task WithoutASigningKey_NothingIsWritten_AndTheHostStillStarts()
        {
            await Db.KeyDeleteAsync(OsJwksPublisher.Key);
            using var issuer = Issuer(string.Empty);
            var publisher = Publisher(issuer, Db, string.Empty);

            await publisher.StartAsync(CancellationToken.None);
            await publisher.StopAsync(CancellationToken.None);

            (await Db.KeyExistsAsync(OsJwksPublisher.Key)).Should().BeFalse();
        }
    }
}
