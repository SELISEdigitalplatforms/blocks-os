using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Monitor.Models;
using Monitor.DomainService.Monitor.Services;
using Monitor.DomainService.Tests.Shared;
using Monitor.DomainService.Validators;
using FluentAssertions;
using Moq;

namespace Monitor.DomainService.Tests.Validators
{
    public class SaveMonitorConfigurationRequestValidatorTests
    {
        private readonly Mock<IMonitorConfigurationRepoService> _repo = new();

        public SaveMonitorConfigurationRequestValidatorTests()
        {
            _repo.Setup(r => r.GetConfigurationListByTenantIdAsync(It.IsAny<string>()))
                .ReturnsAsync(new List<MonitorConfiguration>());
            _repo.Setup(r => r.GetByUrlAsync(It.IsAny<string>())).ReturnsAsync((MonitorConfiguration)null);
        }

        private SaveMonitorConfigurationRequestValidator Sut(string address = "8.8.8.8") => new(_repo.Object, TestMonitorGuard.ResolvingTo(address));

        private static SaveMonitorConfigurationRequest Valid() => new()
        {
            ProjectKey = "proj",
            Name = "Api",
            Url = "https://api.test/health"
        };

        [Fact]
        public async Task Validate_ValidRequest_Passes()
        {
            var result = await Sut().ValidateAsync(Valid());
            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_MissingProjectKey_Fails()
        {
            var req = Valid();
            req.ProjectKey = "";
            var result = await Sut().ValidateAsync(req);
            result.Errors.Select(e => e.ErrorMessage).Should().Contain("ProjectKey is required.");
        }

        [Fact]
        public async Task Validate_TooManyMonitors_Fails()
        {
            _repo.Setup(r => r.GetConfigurationListByTenantIdAsync("proj"))
                .ReturnsAsync(Enumerable.Range(0, 30).Select(i => new MonitorConfiguration { ItemId = i.ToString() }).ToList());

            var result = await Sut().ValidateAsync(Valid());

            result.Errors.Select(e => e.ErrorMessage).Should().Contain(m => m.Contains("more than 30 monitors"));
        }

        [Fact]
        public async Task Validate_BelowMonitorLimit_Passes()
        {
            _repo.Setup(r => r.GetConfigurationListByTenantIdAsync("proj"))
                .ReturnsAsync(Enumerable.Range(0, 29).Select(i => new MonitorConfiguration { ItemId = i.ToString() }).ToList());

            var result = await Sut().ValidateAsync(Valid());

            result.Errors.Select(e => e.ErrorMessage).Should().NotContain(m => m.Contains("monitors for this project"));
        }

        [Fact]
        public async Task Validate_MissingName_Fails()
        {
            var req = Valid();
            req.Name = "";
            var result = await Sut().ValidateAsync(req);
            result.Errors.Select(e => e.ErrorMessage).Should().Contain("Monitor name is required.");
        }

        [Fact]
        public async Task Validate_MissingUrl_Fails()
        {
            var req = Valid();
            req.Url = "";
            var result = await Sut().ValidateAsync(req);
            result.Errors.Select(e => e.ErrorMessage).Should().Contain("URL is required.");
        }

        [Theory]
        [InlineData("not-a-url")]
        [InlineData("ftp://example.com")]
        public async Task Validate_InvalidUrlScheme_Fails(string url)
        {
            var req = Valid();
            req.Url = url;
            var result = await Sut().ValidateAsync(req);
            result.Errors.Select(e => e.ErrorMessage).Should().Contain(m => m.Contains("URL is not valid"));
        }

        [Fact]
        public async Task Validate_DuplicateUrl_Fails()
        {
            _repo.Setup(r => r.GetByUrlAsync("https://api.test/health"))
                .ReturnsAsync(new MonitorConfiguration { ItemId = "existing" });

            var result = await Sut().ValidateAsync(Valid());

            result.Errors.Select(e => e.ErrorMessage).Should().Contain(m => m.Contains("URL already exists"));
        }

        [Theory]
        [InlineData("http://169.254.169.254/metadata/instance")]
        [InlineData("http://168.63.129.16/")]
        [InlineData("http://20.50.1.10/")]
        [InlineData("http://2130706433/")]
        [InlineData("http://[::1]/")]
        [InlineData("http://localhost:5000/")]
        [InlineData("http://my-service/")]
        [InlineData("http://blocks-os-net-react-api.default.svc.cluster.local/api/version")]
        public async Task Validate_UrlThatIsNotAPublicDomain_Fails(string url)
        {
            var req = Valid();
            req.Url = url;
            var result = await Sut().ValidateAsync(req);
            result.Errors.Select(e => e.ErrorMessage).Should().ContainSingle().Which.Should().Contain("public domain name");
        }

        [Fact]
        public async Task Validate_PrivateAndUnknownDomains_FailWithTheSameMessage()
        {
            var privateHost = await Sut("10.0.0.5").ValidateAsync(Valid());
            var unknownHost = await new SaveMonitorConfigurationRequestValidator(_repo.Object, TestMonitorGuard.UnknownHost()).ValidateAsync(Valid());

            privateHost.IsValid.Should().BeFalse();
            unknownHost.Errors.Select(e => e.ErrorMessage).Should().Equal(privateHost.Errors.Select(e => e.ErrorMessage));
        }
    }

    public class UpdateMonitorConfigurationRequestValidatorTests
    {
        private readonly Mock<IMonitorConfigurationRepoService> _repo = new();

        public UpdateMonitorConfigurationRequestValidatorTests()
        {
            _repo.Setup(r => r.GetByUrlAsync(It.IsAny<string>())).ReturnsAsync((MonitorConfiguration)null);
        }

        private UpdateMonitorConfigurationRequestValidator Sut(string address = "8.8.8.8") => new(_repo.Object, TestMonitorGuard.ResolvingTo(address));

        [Fact]
        public async Task Validate_ValidRequest_Passes()
        {
            var result = await Sut().ValidateAsync(new UpdateMonitorConfigurationRequest { ItemId = "m1", Url = "https://a.test" });
            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_MissingItemId_Fails()
        {
            var result = await Sut().ValidateAsync(new UpdateMonitorConfigurationRequest { ItemId = "", Url = "https://a.test" });
            result.Errors.Select(e => e.ErrorMessage).Should().Contain("ItemId is required for update.");
        }

        [Fact]
        public async Task Validate_EmptyUrl_SkipsUrlRules()
        {
            // The Url rule chain is gated by When(url not empty), so a missing URL is allowed on update.
            var result = await Sut().ValidateAsync(new UpdateMonitorConfigurationRequest { ItemId = "m1", Url = null });
            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_InvalidUrl_Fails()
        {
            var result = await Sut().ValidateAsync(new UpdateMonitorConfigurationRequest { ItemId = "m1", Url = "not-a-url" });
            result.Errors.Select(e => e.ErrorMessage).Should().Contain(m => m.Contains("URL is not valid"));
        }

        [Fact]
        public async Task Validate_AbsoluteUrlWithWrongScheme_Fails()
        {
            // A well-formed absolute URI with a non-HTTP scheme is rejected by the scheme check.
            var result = await Sut().ValidateAsync(new UpdateMonitorConfigurationRequest { ItemId = "m1", Url = "ftp://example.com" });
            result.Errors.Select(e => e.ErrorMessage).Should().Contain(m => m.Contains("URL is not valid"));
        }

        [Fact]
        public async Task Validate_DuplicateUrlOwnedByAnotherMonitor_Fails()
        {
            _repo.Setup(r => r.GetByUrlAsync("https://a.test"))
                .ReturnsAsync(new MonitorConfiguration { ItemId = "other" });

            var result = await Sut().ValidateAsync(new UpdateMonitorConfigurationRequest { ItemId = "m1", Url = "https://a.test" });

            result.Errors.Select(e => e.ErrorMessage).Should().Contain(m => m.Contains("URL already exists"));
        }

        [Fact]
        public async Task Validate_DuplicateUrlOwnedBySameMonitor_Passes()
        {
            _repo.Setup(r => r.GetByUrlAsync("https://a.test"))
                .ReturnsAsync(new MonitorConfiguration { ItemId = "m1" });

            var result = await Sut().ValidateAsync(new UpdateMonitorConfigurationRequest { ItemId = "m1", Url = "https://a.test" });

            result.IsValid.Should().BeTrue();
        }

        [Theory]
        [InlineData("http://169.254.169.254/metadata/instance?api-version=2021-02-01")]
        [InlineData("http://168.63.129.16/")]
        [InlineData("http://127.0.0.1:1/x")]
        public async Task Validate_ChangedToAnInternalAddress_Fails(string url)
        {
            _repo.Setup(r => r.GetConfigurationAsync("m1")).ReturnsAsync(new MonitorConfiguration { ItemId = "m1", Url = "https://a.test" });

            var result = await Sut().ValidateAsync(new UpdateMonitorConfigurationRequest { ItemId = "m1", Url = url });

            result.Errors.Select(e => e.ErrorMessage).Should().ContainSingle().Which.Should().Contain("public domain name");
        }

        [Fact]
        public async Task Validate_ChangedToADomainOnAPrivateAddress_Fails()
        {
            _repo.Setup(r => r.GetConfigurationAsync("m1")).ReturnsAsync(new MonitorConfiguration { ItemId = "m1", Url = "https://a.test" });

            var result = await Sut("169.254.169.254").ValidateAsync(new UpdateMonitorConfigurationRequest { ItemId = "m1", Url = "https://evil.test" });

            result.IsValid.Should().BeFalse();
        }

        [Theory]
        [InlineData("https://down.test")]
        [InlineData("http://20.50.1.10/")]
        public async Task Validate_UnchangedUrl_IsNotCheckedAgain(string url)
        {
            _repo.Setup(r => r.GetConfigurationAsync("m1")).ReturnsAsync(new MonitorConfiguration { ItemId = "m1", Url = url });
            var sut = new UpdateMonitorConfigurationRequestValidator(_repo.Object, TestMonitorGuard.UnknownHost());

            var result = await sut.ValidateAsync(new UpdateMonitorConfigurationRequest { ItemId = "m1", Url = url, Name = "Renamed" });

            result.IsValid.Should().BeTrue();
        }
    }
}
