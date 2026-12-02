using System.Text.Json;
using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Runtime;
using Functions.DomainService.TenantApp.Tenants;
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

        private BootstrapComposer Composer(string blocksBaseUrl = "")
        {
            var tenants = new Mock<ITenants>();
            tenants.Setup(t => t.GetTenantByID(TenantId)).Returns(_project);
            var jwt = new Mock<ITenantJwtReader>();
            jwt.Setup(j => j.ReadAsync(TenantId, It.IsAny<CancellationToken>())).ReturnsAsync(new TenantJwt());
            var logins = new Mock<ITenantLoginService>();
            logins.Setup(l => l.GetOrIssueAsync(TenantId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new TenantLogins("fn-user", "redis-pass", null, null, null));
            var options = Options.Create(new FunctionAppOptions
            {
                Redis = new FunctionAppOptions.RedisLoginOptions { Url = "redis://redis.example:6379" },
                Blocks = new FunctionAppOptions.BlocksApiOptions { BaseUrl = blocksBaseUrl },
            });
            return new BootstrapComposer(tenants.Object, jwt.Object, logins.Object, options, NullLogger<BootstrapComposer>.Instance);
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
    }
}
