using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis.Entities.Data;
using Configuration.DomainService.Storage;
using Configuration.DomainService.Storage.Repositories;
using Configuration.DomainService.Storage.RequestModel;
using Configuration.DomainService.Storage.Services;
using Configuration.DomainService.Webhooks;
using DomainService.Configuration;
using DomainService.Storage.Services;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Moq;

namespace Configuration.DomainService.Tests.Services
{
    public class StorageConnectionTestServiceTests
    {
        private static readonly IPAddress _address = IPAddress.Parse("93.184.216.34");

        private readonly Mock<IStorageConfigurationRepository> _repo = new();
        private readonly Mock<IStorageConfigurationProvider> _provider = new();
        private readonly Mock<IValidator<SaveStorageConfigurationRequest>> _validator = new();
        private readonly Mock<IWebhookAddressGuard> _guard = new();
        private readonly Mock<ISftpConnectionTester> _tester = new();

        public StorageConnectionTestServiceTests()
        {
            GivenErrors();
            _guard.Setup(g => g.ResolveAllowedAsync("sftp.example.com", It.IsAny<CancellationToken>())).ReturnsAsync(_address);
            GivenResult(SftpConnectionTestStatus.Connected);
        }

        private void GivenErrors(params ValidationFailure[] errors) =>
            _validator.Setup(v => v.ValidateAsync(It.IsAny<SaveStorageConfigurationRequest>(), It.IsAny<CancellationToken>()))
                      .ReturnsAsync(new ValidationResult(errors));

        private void GivenResult(SftpConnectionTestStatus status, string? fingerprint = null) =>
            _tester.Setup(t => t.TestAsync(It.IsAny<StorageConfiguration>(), _address, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                   .ReturnsAsync(new SftpConnectionTestResult(status, fingerprint));

        private void GivenSaved(StorageSettings settings, string? password = "saved-password")
        {
            settings.ItemId = "id";
            settings.Name = "files";
            _repo.Setup(r => r.GetByItemIdAsync("id")).ReturnsAsync(new StoredStorageConfiguration(settings, null));
            _provider.Setup(p => p.GetByNameAsync("files", It.IsAny<CancellationToken>()))
                     .ReturnsAsync(new StorageConfiguration { Name = "files", Host = "sftp.example.com", UserName = "saved-user", Password = password });
        }

        private static SaveStorageConfigurationRequest NewSftp() => new()
        {
            StorageStrategy = "SftpStorage", Host = "sftp.example.com", Port = "2222", UserName = "user", Password = "password",
            RemoteBasePath = "/data", HostKeyFingerprint = "SHA256:expected",
        };

        private Task<TestStorageConnectionResponse> TestAsync(SaveStorageConfigurationRequest request) =>
            new StorageConnectionTestService(_repo.Object, _provider.Object, _validator.Object, _guard.Object, _tester.Object)
                .TestAsync(request, CancellationToken.None);

        private async Task RefusedOnAsync(SaveStorageConfigurationRequest request, string field, string message)
        {
            var response = await TestAsync(request);

            response.IsSuccess.Should().BeFalse();
            response.Status.Should().BeNull();
            response.Errors.Should().BeEquivalentTo(new Dictionary<string, string> { [field] = message });
            _tester.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task New_TriesWhatIsInTheRequest_AtTheCheckedAddress()
        {
            GivenResult(SftpConnectionTestStatus.Connected, "SHA256:presented");

            var response = await TestAsync(NewSftp());

            response.IsSuccess.Should().BeTrue();
            response.Status.Should().Be("connected");
            response.HostKeyFingerprint.Should().Be("SHA256:presented");
            _tester.Verify(t => t.TestAsync(
                It.Is<StorageConfiguration>(c => c.Port == "2222" && c.UserName == "user" && c.Password == "password" && c.RemoteBasePath == "/data"),
                _address, "SHA256:expected", It.IsAny<CancellationToken>()), Times.Once);
            _repo.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData(SftpConnectionTestStatus.ServerNotReached, "server_not_reached")]
        [InlineData(SftpConnectionTestStatus.HostKeyRefused, "host_key_refused")]
        [InlineData(SftpConnectionTestStatus.LoginRefused, "login_refused")]
        [InlineData(SftpConnectionTestStatus.FolderNotWritable, "folder_not_writable")]
        public async Task AFailure_SaysWhichStepFailed(SftpConnectionTestStatus result, string status)
        {
            GivenResult(result);

            var response = await TestAsync(NewSftp());

            response.IsSuccess.Should().BeFalse();
            response.Status.Should().Be(status);
        }

        [Fact]
        public async Task New_ReportsInvalidConnectionFields_AndIgnoresTheRestOfTheForm()
        {
            GivenErrors(new ValidationFailure("Name", "empty"));
            (await TestAsync(NewSftp())).IsSuccess.Should().BeTrue("a configuration can be tried before it has a name");
            _tester.Invocations.Clear();

            GivenErrors(new ValidationFailure("Name", "empty"), new ValidationFailure("UserName", "short"), new ValidationFailure("UserName", "other"));
            await RefusedOnAsync(NewSftp(), "UserName", "short");
        }

        [Fact]
        public async Task AHostWithoutAPublicAddress_IsNotContacted()
        {
            _guard.Setup(g => g.ResolveAllowedAsync("sftp.example.com", It.IsAny<CancellationToken>())).ThrowsAsync(new WebhookAddressRejectedException());
            await RefusedOnAsync(NewSftp(), "Host", StorageConfigurationMessages.HostNotPublic);

            _guard.Setup(g => g.ResolveAllowedAsync("sftp.example.com", It.IsAny<CancellationToken>())).ThrowsAsync(new SocketException());
            await RefusedOnAsync(NewSftp(), "Host", StorageConfigurationMessages.HostNotPublic);
        }

        [Theory]
        [InlineData("Azure")]
        [InlineData(null)]
        public async Task New_OtherProviders_AreRefused(string? strategy) =>
            await RefusedOnAsync(new SaveStorageConfigurationRequest { StorageStrategy = strategy }, "StorageStrategy", StorageConfigurationMessages.OnlySftpCanBeTested);

        [Theory]
        [InlineData(null, "SHA256:saved")]
        [InlineData("", "")]
        [InlineData("SHA256:typed", "SHA256:typed")]
        public async Task Saved_UsesTheSavedAddressAndLogin_AndOnlyTheFingerprintFromTheRequest(string? sent, string expected)
        {
            GivenSaved(new StorageSettings { StorageStrategy = "SftpStorage", HostKeyFingerprint = "SHA256:saved" });
            var request = NewSftp();
            request.UpdateRequest = true;
            request.ItemId = "id";
            request.Host = "attacker.example.com";
            request.HostKeyFingerprint = sent;

            (await TestAsync(request)).IsSuccess.Should().BeTrue();

            _guard.Verify(g => g.ResolveAllowedAsync("attacker.example.com", It.IsAny<CancellationToken>()), Times.Never);
            _tester.Verify(t => t.TestAsync(
                It.Is<StorageConfiguration>(c => c.Host == "sftp.example.com" && c.UserName == "saved-user" && c.Password == "saved-password"),
                _address, expected, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData("SftpStorage", true)]
        [InlineData("AWS", false)]
        public async Task Saved_ThePlatformsServerAndOtherProviders_AreRefused(string strategy, bool platformManaged)
        {
            GivenSaved(new StorageSettings { StorageStrategy = strategy, IsPlatformManaged = platformManaged });

            await RefusedOnAsync(new SaveStorageConfigurationRequest { UpdateRequest = true, ItemId = "id" },
                "StorageStrategy", StorageConfigurationMessages.OnlySftpCanBeTested);
            _provider.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Saved_Unknown_OrWithoutItsPassword_IsRefused()
        {
            await RefusedOnAsync(new SaveStorageConfigurationRequest { UpdateRequest = true, ItemId = "gone" }, "ItemId", StorageConfigurationMessages.NotFound);

            GivenSaved(new StorageSettings { StorageStrategy = "SftpStorage" }, password: null);
            await RefusedOnAsync(new SaveStorageConfigurationRequest { UpdateRequest = true, ItemId = "id" }, "Password", StorageConfigurationMessages.LoginNotAvailable);
        }
    }
}
