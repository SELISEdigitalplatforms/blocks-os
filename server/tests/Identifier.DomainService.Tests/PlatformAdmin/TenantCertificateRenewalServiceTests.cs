using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Blocks.Genesis;
using FluentAssertions;
using Identifier.DomainService.Certificate;
using Identifier.DomainService.PlatformAdmin.Certificates;
using Identifier.DomainService.Projects;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StackExchange.Redis;

namespace Identifier.DomainService.Tests.PlatformAdmin
{
    /// <summary>
    /// Renewing a tenant's token certificate: the same generation and storage as provisioning, in an order that never
    /// points a tenant at a key that is not stored yet, and with both cached halves dropped together.
    /// </summary>
    public class TenantCertificateRenewalServiceTests
    {
        private const string TenantId = "DTENANT0001";
        private const string ItemId = "item-1";
        private const string PrivateName = "hashed-private-name";
        private const string NewPath = "https://storage.example/cert.pfx";

        private readonly Mock<IProjectRepository> _repository = new(MockBehavior.Strict);
        private readonly Mock<IProjectManagementService> _projects = new(MockBehavior.Strict);
        private readonly Mock<ICertificateManager> _certificates = new(MockBehavior.Strict);
        private readonly Mock<ITenants> _tenants = new();
        private readonly Mock<ICacheClient> _cache = new();
        private readonly Mock<IDatabase> _redis = new();
        private readonly List<string> _calls = [];

        public TenantCertificateRenewalServiceTests()
        {
            _cache.Setup(c => c.CacheDatabase()).Returns(_redis.Object);
            _redis.Setup(r => r.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(), When.NotExists))
                .ReturnsAsync(true);
            _redis.Setup(r => r.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
                .Callback(() => _calls.Add("unlock")).ReturnsAsync(true);
            _cache.Setup(c => c.RemoveKeyAsync(It.IsAny<string>()))
                .Callback<string>(key => _calls.Add("drop " + key)).ReturnsAsync(true);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>()))
                .Callback(() => _calls.Add("broadcast")).Returns(Task.CompletedTask);
        }

        private static Tenant NewTenant(CertificateStorageType storage = CertificateStorageType.Azure) => new()
        {
            ItemId = ItemId,
            TenantId = TenantId,
            DbConnectionString = "mongodb://unused",
            JwtTokenParameters = new JwtTokenParameters
            {
                Issuer = "iss",
                Subject = "subject",
                IssueDate = DateTime.UtcNow.AddDays(-700),
                CertificateValidForNumberOfDays = 730,
                PrivateCertificatePassword = "private-pass",
                PublicCertificatePassword = "public-pass",
                CertificateStorageType = storage,
            },
        };

        private static X509Certificate2 SelfSigned()
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        }

        private void ArrangeTenant(Tenant tenant, string publicPath = NewPath)
        {
            _repository.Setup(r => r.GetByTenantIdAsync(TenantId)).ReturnsAsync(tenant);
            _repository.Setup(r => r.GetByIdAsync(ItemId)).ReturnsAsync(tenant);
            _certificates.Setup(c => c.GenerateCertificates(tenant.JwtTokenParameters)).Returns(() => (SelfSigned(), SelfSigned()));
            _certificates.Setup(c => c.GeneratePrivateCertificateName(TenantId, ItemId)).Returns(PrivateName);
            _projects.Setup(p => p.UploadPublicCertificateAsync(It.IsAny<X509Certificate2>(), tenant))
                .Callback(() => _calls.Add("public")).ReturnsAsync(publicPath);
            _certificates.Setup(c => c.UploadPrivateCertificateAsync(CertificateStorageType.Azure, It.IsAny<X509Certificate2>(), "private-pass", PrivateName))
                .Callback(() => _calls.Add("private")).Returns(Task.CompletedTask);
            _repository.Setup(r => r.ReplaceTenantCertificateAsync(PrivateName, It.IsAny<string>(), It.IsAny<string?>()))
                .Callback(() => _calls.Add("private")).Returns(Task.CompletedTask);
            _repository.Setup(r => r.SetRenewedCertificateAsync(ItemId, NewPath, It.IsAny<DateTime>()))
                .Callback(() => _calls.Add("tenant")).Returns(Task.CompletedTask);
        }

        private TenantCertificateRenewalService NewService() => new(
            _repository.Object, _projects.Object, _certificates.Object, _tenants.Object, _cache.Object,
            NullLogger<TenantCertificateRenewalService>.Instance);

        [Fact]
        public async Task Renew_stores_the_new_pair_then_points_the_tenant_at_it_and_drops_both_cached_halves()
        {
            ArrangeTenant(NewTenant());
            var before = DateTime.UtcNow;

            var response = await NewService().RenewAsync(new RenewTenantCertificateRequest { TenantId = " " + TenantId + " " });

            response.IsSuccess.Should().BeTrue();
            _calls.Should().Equal(
                "public", "private", "tenant", "broadcast",
                "drop tetocertpublic::" + TenantId, "drop " + PrivateName,
                "unlock");
            _repository.Verify(r => r.SetRenewedCertificateAsync(ItemId, NewPath, It.Is<DateTime>(d => d >= before && d <= DateTime.UtcNow)));
            response.CertificateExpiresAt.Should().Be(response.CertificateIssuedAt!.Value.AddDays(730));
            response.CertificateDaysRemaining.Should().Be(730);
        }

        [Fact]
        public async Task Renew_replaces_a_mongodb_stored_private_key_instead_of_adding_a_second_row()
        {
            ArrangeTenant(NewTenant(CertificateStorageType.Mongodb));

            var response = await NewService().RenewAsync(new RenewTenantCertificateRequest { TenantId = TenantId });

            response.IsSuccess.Should().BeTrue();
            _repository.Verify(r => r.ReplaceTenantCertificateAsync(PrivateName, It.Is<string>(v => v.Length > 0), It.IsAny<string?>()), Times.Once);
            _certificates.Verify(c => c.UploadPrivateCertificateAsync(It.IsAny<CertificateStorageType>(), It.IsAny<X509Certificate2>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task Renew_refuses_a_file_system_key_without_touching_anything()
        {
            _repository.Setup(r => r.GetByTenantIdAsync(TenantId)).ReturnsAsync(NewTenant(CertificateStorageType.Filefilesystem));

            var response = await NewService().RenewAsync(new RenewTenantCertificateRequest { TenantId = TenantId });

            response.IsSuccess.Should().BeFalse();
            _calls.Should().BeEmpty();
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public async Task Renew_refuses_an_empty_tenant_id(string tenantId)
        {
            var response = await NewService().RenewAsync(new RenewTenantCertificateRequest { TenantId = tenantId });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("TenantId");
        }

        [Fact]
        public async Task Renew_refuses_an_unknown_tenant()
        {
            _repository.Setup(r => r.GetByTenantIdAsync(TenantId)).ReturnsAsync((Tenant)null!);

            var response = await NewService().RenewAsync(new RenewTenantCertificateRequest { TenantId = TenantId });

            response.IsSuccess.Should().BeFalse();
            _calls.Should().BeEmpty();
        }

        [Fact]
        public async Task Renew_refuses_while_another_renewal_of_the_tenant_runs()
        {
            ArrangeTenant(NewTenant());
            _redis.Setup(r => r.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(), When.NotExists))
                .ReturnsAsync(false);

            var response = await NewService().RenewAsync(new RenewTenantCertificateRequest { TenantId = TenantId });

            response.IsSuccess.Should().BeFalse();
            _calls.Should().BeEmpty("the running renewal's lock is not released by the refused one");
        }

        [Fact]
        public async Task Renew_changes_nothing_when_the_public_certificate_upload_returns_no_path()
        {
            ArrangeTenant(NewTenant(), publicPath: "");

            var response = await NewService().RenewAsync(new RenewTenantCertificateRequest { TenantId = TenantId });

            response.IsSuccess.Should().BeFalse();
            _calls.Should().Equal("public", "unlock");
        }

        [Fact]
        public async Task Renew_leaves_the_tenant_alone_and_releases_the_lock_when_storing_the_private_key_fails()
        {
            ArrangeTenant(NewTenant());
            _certificates.Setup(c => c.UploadPrivateCertificateAsync(CertificateStorageType.Azure, It.IsAny<X509Certificate2>(), It.IsAny<string>(), PrivateName))
                .ThrowsAsync(new InvalidOperationException("vault down"));

            var act = () => NewService().RenewAsync(new RenewTenantCertificateRequest { TenantId = TenantId });

            await act.Should().ThrowAsync<InvalidOperationException>();
            _calls.Should().Equal("public", "unlock");
        }

        [Theory]
        [InlineData("2026-12-02T23:59:00Z", "2026-12-02T00:00:00Z", 0)]
        [InlineData("2026-12-03T00:01:00Z", "2026-12-02T23:59:00Z", 1)]
        [InlineData("2026-11-30T10:00:00Z", "2026-12-02T10:00:00Z", -2)]
        public void DaysRemaining_counts_whole_utc_calendar_days(string expires, string now, int expected)
        {
            CertificateExpiry.DaysRemaining(DateTime.Parse(expires).ToUniversalTime(), DateTime.Parse(now).ToUniversalTime())
                .Should().Be(expected);
        }
    }
}
