using System.Text.Json;
using Blocks.Genesis;
using Blocks.TestSupport;
using FluentAssertions;
using Identifier.DomainService.PlatformAdmin.Access;
using Identifier.DomainService.PlatformAdmin.Tenants;
using Identifier.DomainService.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using static Identifier.DomainService.Tests.PlatformAdmin.PlatformAdminTestContext;

namespace Identifier.DomainService.Tests.PlatformAdmin
{
    /// <summary>
    /// The platform admin's database reads against a real MongoDB: the permission match the menu relies on, and the tenant
    /// list (paging, filters, and above all that no secret field of a tenant document ever leaves the server). The shared
    /// fixture keeps one database for the whole collection, so each test works on its own resource or environment value.
    /// </summary>
    [Collection(MongoIntegrationCollection.Name)]
    public class PlatformAdminIntegrationTests
    {
        private readonly MongoIntegrationFixture _fixture;

        public PlatformAdminIntegrationTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        // ---- Permission match ----

        private PlatformAdminAccess NewAccess() =>
            new(Tenants().Object, _fixture.DbContextProvider, NullLogger<PlatformAdminAccess>.Instance);

        private async Task<string> SeedPermissionAsync(string[] roles, string organizationId = "default")
        {
            var resource = "blocks-os::platform-admin::it-" + Guid.NewGuid().ToString("N");
            await _fixture.Collection<BsonDocument>("Permissions").InsertOneAsync(new BsonDocument
            {
                { "_id", Guid.NewGuid().ToString() },
                { "Name", "Platform admin test" },
                { "Type", 1 },
                { "Resource", resource },
                { "ResourceGroup", "blocks-os" },
                { "IsBuiltIn", false },
                { "Roles", new BsonArray(roles) },
                { "OrganizationId", organizationId },
                { "Tags", new BsonArray() },
            });
            return resource;
        }

        [Fact]
        public async Task HasPermission_is_true_when_one_of_the_token_roles_is_on_the_root_row()
        {
            var resource = await SeedPermissionAsync(["cloudadmin"]);
            using var _ = new PlatformAdminTestContext(RootTenantId, roles: ["clouduser", "cloudadmin"]);

            (await NewAccess().HasPermissionAsync(resource)).Should().BeTrue();
        }

        [Fact]
        public async Task HasPermission_is_false_for_a_root_project_member_without_the_role()
        {
            var resource = await SeedPermissionAsync(["cloudadmin"]);
            using var _ = new PlatformAdminTestContext(RootTenantId, roles: ["clouduser"]);

            (await NewAccess().HasPermissionAsync(resource)).Should().BeFalse();
        }

        [Fact]
        public async Task HasPermission_is_false_when_the_row_is_in_another_organization()
        {
            var resource = await SeedPermissionAsync(["cloudadmin"], organizationId: "org-other");
            using var _ = new PlatformAdminTestContext(RootTenantId, roles: ["cloudadmin"]);

            (await NewAccess().HasPermissionAsync(resource)).Should().BeFalse();
        }

        [Fact]
        public async Task HasPermission_accepts_a_direct_grant_only_when_the_row_exists()
        {
            var resource = await SeedPermissionAsync([]);
            using (new PlatformAdminTestContext(RootTenantId, permissions: [resource]))
            {
                (await NewAccess().HasPermissionAsync(resource)).Should().BeTrue();
            }

            var unseeded = "blocks-os::platform-admin::it-missing-" + Guid.NewGuid().ToString("N");
            using (new PlatformAdminTestContext(RootTenantId, permissions: [unseeded]))
            {
                (await NewAccess().HasPermissionAsync(unseeded)).Should().BeFalse();
            }
        }

        [Fact]
        public async Task HasPermission_is_false_when_no_row_exists()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId, roles: ["cloudadmin"]);

            (await NewAccess().HasPermissionAsync("blocks-os::platform-admin::it-none-" + Guid.NewGuid().ToString("N"))).Should().BeFalse();
        }

        // ---- Tenant list ----

        private const string SecretConnectionString = "mongodb://secret-user:secret-pass@db.internal:27017";
        private const string SecretSalt = "salt-secret-value";
        private const string SecretCertificatePassword = "cert-secret-value";

        private PlatformTenantService NewService()
        {
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns("mongodb://localhost:27017");
            secret.SetupGet(s => s.RootDatabaseName).Returns(IdentifierConstants.RootDatabaseName);
            return new PlatformTenantService(_fixture.DbContextProvider, secret.Object);
        }

        /// <summary>Inserts tenants in a fresh environment value (the test's filter) and returns that value.</summary>
        private async Task<string> SeedTenantsAsync(params (string Name, DateTime Created, bool Disabled, string[] Domains)[] tenants)
        {
            var environment = "it-" + Guid.NewGuid().ToString("N")[..12];
            var docs = tenants.Select(t => new BsonDocument
            {
                { "_id", Guid.NewGuid().ToString() },
                { "TenantId", Guid.NewGuid().ToString("N").ToUpperInvariant() },
                { "Name", t.Name },
                { "Environment", environment },
                { "TenantGroupId", "grp-" + environment },
                { "IsDisabled", t.Disabled },
                { "IsRootTenant", false },
                { "CreatedDate", t.Created },
                { "CreatedBy", "creator-1" },
                { "DBName", "db_" + Guid.NewGuid().ToString("N") },
                { "DbConnectionString", SecretConnectionString },
                { "TenantSalt", SecretSalt },
                { "JwtTokenParameters", new BsonDocument { { "Issuer", "iss" }, { "PrivateCertificatePassword", SecretCertificatePassword } } },
                { "ThirdPartyJwtTokenParameters", new BsonDocument { { "ClientSecret", SecretCertificatePassword } } },
                { "Applications", new BsonArray(t.Domains.Select(d => new BsonDocument { { "Domain", d }, { "CookieDomain", d }, { "IsDomainVerified", true } })) },
            });
            await _fixture.Collection<BsonDocument>(IdentifierConstants.TenantCollectionName).InsertManyAsync(docs);
            return environment;
        }

        [Fact]
        public async Task GetTenants_never_returns_a_secret_field()
        {
            var environment = await SeedTenantsAsync(("Secret Holder", DateTime.UtcNow, false, ["a.example.com"]));

            var response = await NewService().GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment });

            response.IsSuccess.Should().BeTrue();
            response.Tenants.Should().ContainSingle();
            var json = JsonSerializer.Serialize(response);
            json.Should().NotContain(SecretConnectionString).And.NotContain("secret-pass")
                .And.NotContain(SecretSalt).And.NotContain(SecretCertificatePassword)
                .And.NotContain("DbConnectionString").And.NotContain("TenantSalt").And.NotContain("JwtTokenParameters").And.NotContain("DBName");
        }

        [Fact]
        public async Task GetTenants_maps_the_safe_fields()
        {
            var created = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
            var environment = await SeedTenantsAsync(("Acme", created, true, ["acme.example.com", "ACME.example.com", "www.acme.example.com"]));

            var tenant = (await NewService().GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment })).Tenants.Single();

            tenant.Name.Should().Be("Acme");
            tenant.Environment.Should().Be(environment);
            tenant.TenantGroupId.Should().Be("grp-" + environment);
            tenant.IsDisabled.Should().BeTrue();
            tenant.IsRootTenant.Should().BeFalse();
            tenant.CreatedDate.Should().Be(created);
            tenant.CreatedBy.Should().Be("creator-1");
            tenant.TenantId.Should().NotBeNullOrEmpty();
            tenant.Domains.Should().BeEquivalentTo(["acme.example.com", "www.acme.example.com"]);
        }

        [Fact]
        public async Task GetTenants_pages_newest_first_with_the_total()
        {
            var now = DateTime.UtcNow;
            var environment = await SeedTenantsAsync(
                ("T1", now.AddDays(-5), false, []), ("T2", now.AddDays(-4), false, []), ("T3", now.AddDays(-3), false, []),
                ("T4", now.AddDays(-2), false, []), ("T5", now.AddDays(-1), false, []));
            var service = NewService();

            var first = await service.GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment, Page = 0, PageSize = 2 });
            var last = await service.GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment, Page = 2, PageSize = 2 });

            first.TotalCount.Should().Be(5);
            first.Tenants.Select(t => t.Name).Should().Equal("T5", "T4");
            last.Tenants.Select(t => t.Name).Should().Equal("T1");
            last.TotalCount.Should().Be(5);
        }

        [Fact]
        public async Task GetTenants_searches_name_and_id_literally_and_case_insensitively()
        {
            var environment = await SeedTenantsAsync(("Alpha (Corp)", DateTime.UtcNow, false, []), ("Beta", DateTime.UtcNow, false, []));
            var service = NewService();

            (await service.GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment, Search = "alpha (" }))
                .Tenants.Select(t => t.Name).Should().Equal("Alpha (Corp)");
            // A pattern is matched as text: ".*" finds nothing.
            (await service.GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment, Search = ".*" }))
                .Tenants.Should().BeEmpty();

            var betaId = (await service.GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment, Search = "beta" })).Tenants.Single().TenantId;
            (await service.GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment, Search = betaId[..10].ToLowerInvariant() }))
                .Tenants.Select(t => t.Name).Should().Equal("Beta");
        }

        /// <summary>Tenants with token certificate settings (null = field missing), in a fresh environment value.</summary>
        private async Task<string> SeedCertificateTenantsAsync(params (string Name, DateTime? Issued, int? Days)[] tenants)
        {
            var environment = "it-" + Guid.NewGuid().ToString("N")[..12];
            var docs = tenants.Select(t =>
            {
                var jwt = new BsonDocument { { "Issuer", "iss" }, { "PrivateCertificatePassword", SecretCertificatePassword }, { "PublicCertificatePassword", SecretCertificatePassword } };
                if (t.Issued.HasValue) jwt["IssueDate"] = t.Issued.Value;
                if (t.Days.HasValue) jwt["CertificateValidForNumberOfDays"] = t.Days.Value;
                return new BsonDocument
                {
                    { "_id", Guid.NewGuid().ToString() },
                    { "TenantId", Guid.NewGuid().ToString("N").ToUpperInvariant() },
                    { "Name", t.Name },
                    { "Environment", environment },
                    { "CreatedDate", DateTime.UtcNow },
                    { "JwtTokenParameters", jwt },
                };
            });
            await _fixture.Collection<BsonDocument>(IdentifierConstants.TenantCollectionName).InsertManyAsync(docs);
            return environment;
        }

        [Fact]
        public async Task GetTenants_returns_the_certificate_expiry_and_days_remaining_but_no_certificate_secret()
        {
            var issued = DateTime.UtcNow.Date.AddDays(-30).AddHours(9);
            var environment = await SeedCertificateTenantsAsync(("Cert", issued, 730));

            var response = await NewService().GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment });
            var tenant = response.Tenants.Single();

            tenant.CertificateIssuedAt.Should().Be(issued);
            tenant.CertificateExpiresAt.Should().Be(issued.AddDays(730));
            tenant.CertificateDaysRemaining.Should().Be(700);
            var json = JsonSerializer.Serialize(response);
            json.Should().NotContain(SecretCertificatePassword).And.NotContain("JwtTokenParameters").And.NotContain("Issuer");
        }

        [Fact]
        public async Task GetTenants_leaves_the_expiry_empty_when_the_tenant_has_no_issue_date_or_validity()
        {
            var environment = await SeedCertificateTenantsAsync(("NoDate", null, 730), ("NoDays", DateTime.UtcNow, null));

            var tenants = (await NewService().GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment })).Tenants;

            tenants.Should().HaveCount(2).And.OnlyContain(t => t.CertificateExpiresAt == null && t.CertificateDaysRemaining == null);
        }

        [Fact]
        public async Task GetTenants_sorts_by_certificate_expiry_both_ways_with_unknown_expiry_last()
        {
            var now = DateTime.UtcNow;
            var environment = await SeedCertificateTenantsAsync(
                ("Later", now.AddDays(-10), 730), ("Unknown", null, null), ("Expired", now.AddDays(-800), 730), ("Soon", now.AddDays(-700), 730));
            var service = NewService();

            var ascending = await service.GetTenantsAsync(new GetPlatformTenantsRequest
            { Environment = environment, SortBy = PlatformTenantSort.CertificateExpiry, Descending = false });
            var descending = await service.GetTenantsAsync(new GetPlatformTenantsRequest
            { Environment = environment, SortBy = PlatformTenantSort.CertificateExpiry, Descending = true });

            ascending.Tenants.Select(t => t.Name).Should().Equal("Expired", "Soon", "Later", "Unknown");
            ascending.Tenants[0].CertificateDaysRemaining.Should().BeNegative();
            descending.Tenants.Select(t => t.Name).Should().Equal("Later", "Soon", "Expired", "Unknown");
        }

        [Fact]
        public async Task GetTenants_pages_a_certificate_expiry_sort()
        {
            var now = DateTime.UtcNow;
            var environment = await SeedCertificateTenantsAsync(
                ("E3", now.AddDays(-3), 10), ("E1", now.AddDays(-5), 10), ("E2", now.AddDays(-4), 10));

            var second = await NewService().GetTenantsAsync(new GetPlatformTenantsRequest
            { Environment = environment, SortBy = PlatformTenantSort.CertificateExpiry, Descending = false, Page = 1, PageSize = 2 });

            second.TotalCount.Should().Be(3);
            second.Tenants.Select(t => t.Name).Should().Equal("E3");
        }

        [Fact]
        public async Task GetTenants_filters_by_disabled()
        {
            var environment = await SeedTenantsAsync(("On", DateTime.UtcNow, false, []), ("Off", DateTime.UtcNow, true, []));
            var service = NewService();

            (await service.GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment, IsDisabled = true }))
                .Tenants.Select(t => t.Name).Should().Equal("Off");
            (await service.GetTenantsAsync(new GetPlatformTenantsRequest { Environment = environment, IsDisabled = false }))
                .Tenants.Select(t => t.Name).Should().Equal("On");
        }

        [Theory]
        [InlineData(-1, 20, null, "Page")]
        [InlineData(0, 0, null, "PageSize")]
        [InlineData(0, 101, null, "PageSize")]
        [InlineData(0, 20, 101, "Search")]
        [InlineData(int.MaxValue, 100, null, "Page")]
        public async Task GetTenants_refuses_a_request_out_of_range(int page, int pageSize, int? searchLength, string field)
        {
            var request = new GetPlatformTenantsRequest
            {
                Page = page,
                PageSize = pageSize,
                Search = searchLength is null ? null : new string('a', searchLength.Value),
            };

            var response = await NewService().GetTenantsAsync(request);

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey(field);
            response.Tenants.Should().BeEmpty();
        }
    }
}
