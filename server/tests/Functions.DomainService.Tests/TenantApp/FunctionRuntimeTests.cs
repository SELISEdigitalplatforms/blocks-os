using System.Security.Claims;
using System.Security.Cryptography;
using FluentAssertions;
using Functions.DomainService.Services;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Runtime;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The pods' runtime API: who may bootstrap, which tenant a token maps to, and what a session may read.</summary>
    public sealed class FunctionRuntimeTests : IDisposable
    {
        private const string Issuer = "https://tenant-cluster.example";
        private const string Tenant = "TENANTA";
        private const string Namespace = "fn-tenanta";
        private const string GoodSession = "fns_good";
        private const string StripeKey = "stripe-key";
        private readonly RSA _clusterKey = RSA.Create(2048);
        private readonly IOptions<FunctionAppOptions> _options = Options.Create(new FunctionAppOptions
        {
            Runtime = new FunctionAppOptions.RuntimeOptions { ClusterIssuer = Issuer, BootstrapPerMinute = 2 },
        });
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IRuntimeSessionStore> _sessions = new();
        private readonly Mock<IBootstrapComposer> _composer = new();
        private readonly Mock<ISecretResolver> _secrets = new();
        private readonly FunctionAppTenantEntity _tenant = new() { TenantId = Tenant, Namespace = Namespace, Runtime = FunctionAppConstants.RuntimePods, SecretNames = [StripeKey] };

        public FunctionRuntimeTests()
        {
            _tenants.Setup(t => t.GetByNamespaceAsync(Namespace, It.IsAny<CancellationToken>())).ReturnsAsync(_tenant);
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(_tenant);
            _sessions.Setup(s => s.IssueAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string t, CancellationToken _) => new RuntimeSession("fns_x", t, DateTimeOffset.UtcNow.AddMinutes(15)));
            _sessions.Setup(s => s.ResolveAsync(GoodSession, It.IsAny<CancellationToken>())).ReturnsAsync(Tenant);
            _composer.Setup(c => c.ComposeAsync(It.IsAny<FunctionAppTenantEntity>(), It.IsAny<RuntimeSession>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((FunctionAppTenantEntity t, RuntimeSession s, CancellationToken _) => new BootstrapResponse { SessionToken = s.Token, Tenant = new TenantInfo { TenantId = t.TenantId } });
        }

        public void Dispose() => _clusterKey.Dispose();

        private string Token(string audience = "blocks-os", string subject = $"system:serviceaccount:{Namespace}:fn-app", int minutes = 10, RSA? key = null)
            => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer,
                Audience = audience,
                Subject = new ClaimsIdentity([new Claim("sub", subject)]),
                NotBefore = DateTime.UtcNow.AddMinutes(-20),
                IssuedAt = DateTime.UtcNow.AddMinutes(-20),
                Expires = DateTime.UtcNow.AddMinutes(minutes),
                SigningCredentials = new SigningCredentials(new RsaSecurityKey(key ?? _clusterKey) { KeyId = "k1" }, SecurityAlgorithms.RsaSha256),
            });

        private StartTokenValidator Validator()
        {
            var keys = new Mock<IClusterKeySource>();
            keys.Setup(k => k.GetKeysAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([new RsaSecurityKey(_clusterKey.ExportParameters(false)) { KeyId = "k1" }]);
            return new StartTokenValidator(keys.Object, _options, NullLogger<StartTokenValidator>.Instance);
        }

        private FunctionRuntimeService Runtime() => new(
            new FunctionRuntimeParts(Validator(), _sessions.Object, new RuntimeRateLimiter(), _composer.Object, new UnavailableWorkflowStarter()),
            _tenants.Object, _secrets.Object, Mock.Of<IFunctionAppAuditWriter>(), _options, NullLogger<FunctionRuntimeService>.Instance);

        [Fact]
        public async Task ValidStartToken_MapsToItsNamespace()
            => (await Validator().ValidateAsync(Token())).Should().Be(Namespace);

        [Fact]
        public async Task WrongAudience_ExpiredToken_ForeignKeyOrOtherServiceAccount_AreRefused()
        {
            using var other = RSA.Create(2048);
            var validator = Validator();

            (await validator.ValidateAsync(Token(audience: "kubernetes"))).Should().BeNull();
            (await validator.ValidateAsync(Token(minutes: -5))).Should().BeNull();
            (await validator.ValidateAsync(Token(key: other))).Should().BeNull();
            (await validator.ValidateAsync(Token(subject: $"system:serviceaccount:{Namespace}:default"))).Should().BeNull();
        }

        [Fact]
        public async Task Bootstrap_AnswersOnlyForTheTokensOwnTenant()
        {
            var answer = await Runtime().BootstrapAsync(Token());

            answer.Tenant.TenantId.Should().Be(Tenant);
            _composer.Verify(c => c.ComposeAsync(It.Is<FunctionAppTenantEntity>(t => t.TenantId == Tenant), It.IsAny<RuntimeSession>(), It.IsAny<CancellationToken>()));
        }

        [Fact]
        public async Task Bootstrap_OfANamespaceWithoutAPodsTenant_IsRefusedAs401()
        {
            var act = () => Runtime().BootstrapAsync(Token(subject: "system:serviceaccount:fn-tenantb:fn-app"));

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(401);
        }

        [Fact]
        public async Task Bootstrap_OfATenantSwitchedBackToOld_IsRefused()
        {
            _tenant.Runtime = FunctionAppConstants.RuntimeOld;

            var act = () => Runtime().BootstrapAsync(Token());

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(401);
        }

        [Fact]
        public async Task Bootstrap_AboveTheRateLimit_Answers429()
        {
            var runtime = Runtime();
            await runtime.BootstrapAsync(Token());
            await runtime.BootstrapAsync(Token());

            var act = () => runtime.BootstrapAsync(Token());

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(429);
        }

        [Fact]
        public async Task Secret_NotOnTheTenantsAllowList_IsNotFound_AndNeverRead()
        {
            var act = () => Runtime().GetSecretAsync(GoodSession, "db-root-password");

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(404);
            _secrets.Verify(s => s.ResolveAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Secret_OnTheAllowList_IsResolvedInTheSessionsTenant()
        {
            _secrets.Setup(s => s.FindIdsByNameAsync(It.IsAny<IReadOnlyCollection<string>>(), Tenant, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<string, IReadOnlyList<string>> { [StripeKey] = ["id-1"] });
            _secrets.Setup(s => s.ResolveAsync(It.IsAny<IReadOnlyCollection<string>>(), Tenant, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<string, string> { ["id-1"] = "value-1" });

            (await Runtime().GetSecretAsync(GoodSession, StripeKey)).Value.Should().Be("value-1");
        }

        [Fact]
        public async Task UnknownSessionToken_IsRefused()
        {
            var act = () => Runtime().RefreshAsync("fns_forged");

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(401);
        }
    }
}
