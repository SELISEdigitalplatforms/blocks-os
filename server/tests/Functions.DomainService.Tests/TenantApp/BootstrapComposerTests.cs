using System.Text.Json;
using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Runtime;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The bootstrap answer: the Blocks API base URL only, and the cookie sign-in settings of the tenant.</summary>
    public sealed class BootstrapComposerTests
    {
        private const string TenantId = "TENANTA";
        private readonly Tenant _project = new()
        {
            TenantId = TenantId,
            DbConnectionString = "mongodb://db.example",
            JwtTokenParameters = new JwtTokenParameters { PrivateCertificatePassword = "test", IssueDate = DateTime.UtcNow },
        };
        private readonly FunctionAppTenantEntity _tenant = new() { TenantId = TenantId };
        private readonly RuntimeSession _session = new("fns_x", TenantId, DateTimeOffset.UtcNow.AddMinutes(15));

        private const string RootId = "ROOT";

        private BootstrapComposer Composer(string blocksBaseUrl = "", string? rootTenantId = null)
        {
            var tenants = new Mock<ITenants>();
            tenants.Setup(t => t.GetTenantByID(TenantId)).Returns(_project);
            var jwt = new Mock<ITenantJwtReader>();
            jwt.Setup(j => j.ReadAsync(TenantId, It.IsAny<CancellationToken>())).ReturnsAsync(new TenantJwt());
            jwt.Setup(j => j.ReadAsync(RootId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new TenantJwt { Issuer = "root-issuer", Audiences = ["root-aud"], PublicKeyPem = "root-pem" });
            var logins = new Mock<ITenantLoginService>();
            logins.Setup(l => l.GetOrIssueAsync(TenantId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new TenantLogins("fn-user", "redis-pass", null, null, null));
            var options = Options.Create(new FunctionAppOptions
            {
                Redis = new FunctionAppOptions.RedisLoginOptions { Url = "redis://redis.example:6379" },
                Blocks = new FunctionAppOptions.BlocksApiOptions { BaseUrl = blocksBaseUrl },
            });
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["RootTenantId"] = rootTenantId })
                .Build();
            return new BootstrapComposer(tenants.Object, jwt.Object, logins.Object, options, NullLogger<BootstrapComposer>.Instance, configuration);
        }

        private static JsonElement Json(BootstrapResponse response) => JsonSerializer.SerializeToElement(response);

        [Fact]
        public async Task Blocks_SendsOnlyTheBaseUrl()
        {
            var json = Json(await Composer("https://api.example.com").ComposeAsync(_tenant, _session));

            var blocks = json.GetProperty("blocks");
            blocks.GetProperty("baseUrl").GetString().Should().Be("https://api.example.com");
            blocks.TryGetProperty("endpoints", out _).Should().BeFalse();
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Tenant_SendsTheWebSocketSwitchNextToThePausedFunctions(bool enabled)
        {
            _tenant.WebSocketsEnabled = enabled;

            var json = Json(await Composer().ComposeAsync(_tenant, _session));

            json.GetProperty("tenant").GetProperty("websocketsEnabled").GetBoolean().Should().Be(enabled);
        }

        [Fact]
        public async Task Auth_HasTheCookieKeyAndTheAppDomains_WithoutStar()
        {
            _project.ThirdPartyJwtTokenParameters = new ThirdPartyJwtTokenParameters { CookieKey = "ext_token" };
            _project.Applications =
            [
                new Applications { Domain = "app.example.com" },
                new Applications { Domain = "*" },
                new Applications { Domain = "https://admin.example.com" },
                new Applications { Domain = "APP.example.com" },
                new Applications { Domain = " " },
            ];

            var auth = (await Composer().ComposeAsync(_tenant, _session)).Auth;

            auth.Should().NotBeNull();
            auth!.ThirdPartyCookieKey.Should().Be("ext_token");
            auth.AllowedOrigins.Should().Equal("app.example.com", "https://admin.example.com");
        }

        [Theory]
        [InlineData("bad name")]
        [InlineData("a;b=c")]
        [InlineData("tokén")]
        public async Task Auth_InvalidCookieName_IsLeftOut(string cookieKey)
        {
            _project.ThirdPartyJwtTokenParameters = new ThirdPartyJwtTokenParameters { CookieKey = cookieKey };
            _project.Applications = [new Applications { Domain = "app.example.com" }];

            var json = Json(await Composer().ComposeAsync(_tenant, _session));

            var auth = json.GetProperty("auth");
            auth.TryGetProperty("thirdPartyCookieKey", out _).Should().BeFalse();
            auth.GetProperty("allowedOrigins").EnumerateArray().Select(e => e.GetString()).Should().Equal("app.example.com");
        }

        [Fact]
        public async Task Auth_NoCookieKeyAndNoDomains_IsLeftOut()
        {
            _project.Applications = [new Applications { Domain = "*" }];

            var json = Json(await Composer().ComposeAsync(_tenant, _session));

            json.TryGetProperty("auth", out _).Should().BeFalse();
        }
    
        [Fact]
        public async Task RootJwt_IsSentWhenTheRootTenantIsKnown_AndLeftOutOtherwise()
        {
            var withRoot = Json(await Composer(rootTenantId: RootId).ComposeAsync(_tenant, _session));
            var root = withRoot.GetProperty("tenant").GetProperty("rootJwt");
            root.GetProperty("tenantId").GetString().Should().Be(RootId);
            root.GetProperty("issuer").GetString().Should().Be("root-issuer");
            root.GetProperty("publicKeyPem").GetString().Should().Be("root-pem");

            var without = Json(await Composer().ComposeAsync(_tenant, _session));
            without.GetProperty("tenant").TryGetProperty("rootJwt", out _).Should().BeFalse();
        }

        [Fact]
        public async Task Snapshot_HasNoLoginsOrSession_ButTheAllowedSecretNames()
        {
            _tenant.SecretNames = ["API_KEY", "SMTP"];
            _tenant.Config = new Dictionary<string, string> { ["region"] = "eu" };

            var snapshot = await Composer("https://api.example.com", RootId).ComposeSnapshotAsync(_tenant);
            var json = JsonSerializer.SerializeToElement(snapshot);

            json.TryGetProperty("redis", out _).Should().BeFalse();
            json.TryGetProperty("mongo", out _).Should().BeFalse();
            json.TryGetProperty("sessionToken", out _).Should().BeFalse();
            json.GetProperty("secretNames").EnumerateArray().Select(e => e.GetString()).Should().Equal("API_KEY", "SMTP");
            json.GetProperty("config").GetProperty("region").GetString().Should().Be("eu");
            json.GetProperty("tenant").GetProperty("rootJwt").GetProperty("tenantId").GetString().Should().Be(RootId);
        }
    }
}
