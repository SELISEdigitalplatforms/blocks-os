using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Proxy.DomainService.Access;
using Proxy.DomainService.Repositories;
using StackExchange.Redis;

namespace Proxy.DomainService.Tests
{
    /// <summary>
    /// A token carries only the permissions assigned to the user directly. For function calls a permission
    /// rule is also met through the caller's roles, as [ProtectedEndPoint] checks it (issue 12283); the
    /// function still sees the token's permissions only. Proxies and webhooks
    /// (<see cref="EndpointAccessAuthorizer.AuthorizeAsync"/>) are unchanged. End to end with a self-signed
    /// certificate standing in for the tenant's.
    /// </summary>
    public sealed class EndpointAccessRolePermissionTests : IDisposable
    {
        private const string TenantId = "tenant-roles";
        private const string RolePermission = "test::fn-trigger::role-check";
        private const string DirectPermission = "blocks-data::object::get-trash";
        private static readonly string[] TestRole = ["fn-trigger-test"];

        private readonly Mock<ITenants> _tenants = new();
        private readonly Mock<ICacheClient> _cacheClient = new();
        private readonly Mock<IDatabase> _cacheDatabase = new();
        private readonly Mock<IPermissionRepository> _repository = new();
        private readonly EndpointAccessAuthorizer _authorizer;
        private readonly X509Certificate2 _cert;

        public EndpointAccessRolePermissionTests()
        {
            BlocksContext.IsTestMode = true;

            _cert = CreateSelfSignedCertificate($"CN={TenantId}");
            _tenants.Setup(t => t.GetTenantByID(TenantId)).Returns(new Tenant
            {
                TenantId = TenantId,
                DbConnectionString = "mongodb://localhost:27017",
                JwtTokenParameters = new JwtTokenParameters
                {
                    PublicCertificatePassword = string.Empty,
                    PrivateCertificatePassword = string.Empty,
                    IssueDate = DateTime.UtcNow,
                },
            });
            _cacheClient.Setup(c => c.CacheDatabase()).Returns(_cacheDatabase.Object);
            _cacheDatabase.Setup(d => d.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
                .ReturnsAsync((RedisValue)_cert.Export(X509ContentType.Pfx));
            RoleGrants();

            _authorizer = new EndpointAccessAuthorizer(
                _tenants.Object, _cacheClient.Object, _repository.Object, Mock.Of<ILogger<EndpointAccessAuthorizer>>());
        }

        public void Dispose()
        {
            BlocksContext.SetContext(null);
            BlocksContext.IsTestMode = false;
            _cert.Dispose();
            GC.SuppressFinalize(this);
        }

        // ---------- the fix ----------

        [Fact]
        public async Task PermissionGrantedOnlyThroughARole_IsAllowed()
        {
            RoleGrants(RolePermission);

            var decision = await AuthorizeAsync(PermissionPolicy(RolePermission), roles: ["fn-trigger-test"], orgId: "default");

            decision.Status.Should().Be(EndpointAccessStatus.Allowed);
            _repository.Verify(l => l.GetRolePermissionsAsync(
                TenantId,
                It.Is<IReadOnlyCollection<string>>(roles => roles.SequenceEqual(TestRole)),
                "default",
                It.Is<IReadOnlyCollection<string>>(asked => asked.SequenceEqual(new[] { RolePermission })),
                It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task PermissionTheRolesDoNotGrant_IsStillForbidden()
        {
            RoleGrants("some::other::permission");

            var decision = await AuthorizeAsync(PermissionPolicy(RolePermission), roles: ["fn-trigger-test"]);

            decision.Status.Should().Be(EndpointAccessStatus.Forbidden);
        }

        [Fact]
        public async Task LookupFindsNothing_OrFailed_IsForbiddenAsBefore()
        {
            RoleGrants();

            var decision = await AuthorizeAsync(PermissionPolicy(RolePermission), roles: ["fn-trigger-test"]);

            decision.Status.Should().Be(EndpointAccessStatus.Forbidden);
        }

        [Fact]
        public async Task AllRequired_OnePermissionDirect_OneThroughARole_IsAllowed()
        {
            RoleGrants(RolePermission);
            var policy = EndpointAccessPolicy.RequireToken();
            policy.Permissions = Rule("all", DirectPermission, RolePermission);

            var decision = await AuthorizeAsync(policy, roles: ["fn-trigger-test"], permissions: [DirectPermission]);

            decision.Status.Should().Be(EndpointAccessStatus.Allowed);
        }

        [Fact]
        public async Task RolesAndPermissionsCombinedWithAnd_RoleRuleStillDecides()
        {
            RoleGrants(RolePermission);
            var policy = PermissionPolicy(RolePermission);
            policy.Roles = Rule("any", "admin");
            policy.Combine = EndpointAccessCombine.And;

            var decision = await AuthorizeAsync(policy, roles: ["fn-trigger-test"]);

            decision.Status.Should().Be(EndpointAccessStatus.Forbidden);
        }

        [Fact]
        public async Task OrganizationRule_StillDecides()
        {
            RoleGrants(RolePermission);
            var policy = PermissionPolicy(RolePermission);
            policy.OrganizationId = "org-b";

            var decision = await AuthorizeAsync(policy, roles: ["fn-trigger-test"], orgId: "org-a");

            decision.Status.Should().Be(EndpointAccessStatus.Forbidden);
        }

        // ---------- unchanged ----------

        [Fact]
        public async Task DirectPermissionInTheToken_IsAllowed_WithoutALookup()
        {
            var decision = await AuthorizeAsync(PermissionPolicy(DirectPermission), roles: ["fn-trigger-test"], permissions: [DirectPermission]);

            decision.Status.Should().Be(EndpointAccessStatus.Allowed);
            VerifyNoLookup();
        }

        [Fact]
        public async Task NoPermissionRule_NoLookup()
        {
            var decision = await AuthorizeAsync(EndpointAccessPolicy.RequireToken(), roles: ["fn-trigger-test"]);

            decision.Status.Should().Be(EndpointAccessStatus.Allowed);
            VerifyNoLookup();
        }

        [Fact]
        public async Task NoRoles_NoLookup()
        {
            var decision = await AuthorizeAsync(PermissionPolicy(RolePermission), roles: []);

            decision.Status.Should().Be(EndpointAccessStatus.Forbidden);
            VerifyNoLookup();
        }

        [Fact]
        public async Task ProxyAndWebhookPath_NeverLooksUpRoles()
        {
            RoleGrants(RolePermission);

            var decision = await _authorizer.AuthorizeAsync(Request(["fn-trigger-test"], null, "default"), TenantId, PermissionPolicy(RolePermission));

            decision.Status.Should().Be(EndpointAccessStatus.Forbidden);
            VerifyNoLookup();
        }

        // ---------- what the function sees: unchanged ----------

        [Fact]
        public async Task AllowedThroughARole_ContextAndUser_KeepTheTokensPermissionsOnly()
        {
            RoleGrants(RolePermission);
            var request = Request(roles: ["fn-trigger-test"], permissions: [DirectPermission]);

            var decision = await _authorizer.AuthorizeWithRolePermissionsAsync(request, TenantId, PermissionPolicy(RolePermission));

            decision.Status.Should().Be(EndpointAccessStatus.Allowed);
            decision.Context!.Permissions.Should().BeEquivalentTo([DirectPermission]);
            request.HttpContext.User.FindAll(BlocksContext.PERMISSION_CLAIM).Select(c => c.Value)
                .Should().BeEquivalentTo([DirectPermission]);
            decision.Principal!.FindAll(BlocksContext.PERMISSION_CLAIM).Select(c => c.Value)
                .Should().BeEquivalentTo([DirectPermission]);
        }

        // ---------- PermissionRepository ----------

        [Fact]
        public void Filter_MatchesTheRoles_TheOrganization_SkipsArchived_AndOnlyThePermissionsAsked()
        {
            var rendered = Render(PermissionRepository.Filter(["fn-trigger-test", "editor"], "org-a", [RolePermission]));

            rendered.ToJson().Should().Be(BsonDocument.Parse(
                "{ Roles: { $in: ['fn-trigger-test', 'editor'] }, OrganizationId: 'org-a', IsArchived: { $ne: true }, Resource: { $in: ['" + RolePermission + "'] } }").ToJson());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("default")]
        public void Filter_BlankOrDefaultOrganization_AlsoMatchesGrantsWithoutOne(string? organizationId)
        {
            var rendered = Render(PermissionRepository.Filter(["fn-trigger-test"], organizationId, [RolePermission]));

            rendered.ToJson().Should().Be(BsonDocument.Parse(
                "{ Roles: { $in: ['fn-trigger-test'] }, $or: [{ OrganizationId: 'default' }, { OrganizationId: null }], IsArchived: { $ne: true }, Resource: { $in: ['" + RolePermission + "'] } }").ToJson());
        }

        [Fact]
        public async Task RepositoryFails_JudgedOnTheTokenAlone()
        {
            _repository.Setup(l => l.GetRolePermissionsAsync(
                    It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new MongoClientException("unreachable"));

            (await AuthorizeAsync(PermissionPolicy(RolePermission), roles: ["fn-trigger-test"])).Status.Should().Be(EndpointAccessStatus.Forbidden);
            (await AuthorizeAsync(PermissionPolicy(DirectPermission), roles: ["fn-trigger-test"], permissions: [DirectPermission])).Status.Should().Be(EndpointAccessStatus.Allowed);
        }

        // ---------- helpers ----------

        private void RoleGrants(params string[] permissions) =>
            _repository.Setup(l => l.GetRolePermissionsAsync(
                    It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(permissions);

        private void VerifyNoLookup() =>
            _repository.Verify(l => l.GetRolePermissionsAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Never);

        private Task<EndpointAccessDecision> AuthorizeAsync(
            EndpointAccessPolicy policy, string[] roles, string[]? permissions = null, string orgId = "default") =>
            _authorizer.AuthorizeWithRolePermissionsAsync(Request(roles, permissions, orgId), TenantId, policy);

        private static EndpointAccessPolicy PermissionPolicy(string permission)
        {
            var policy = EndpointAccessPolicy.RequireToken();
            policy.Permissions = Rule("any", permission);
            return policy;
        }

        private static EndpointAccessRule Rule(string mode, params string[] values) =>
            new() { Mode = mode, Values = values.ToList() };

        private static BsonDocument Render(FilterDefinition<BsonDocument> filter) =>
            filter.Render(new RenderArgs<BsonDocument>(BsonSerializer.LookupSerializer<BsonDocument>(), BsonSerializer.SerializerRegistry));

        private HttpRequest Request(string[] roles, string[]? permissions = null, string orgId = "default")
        {
            var claims = new List<Claim>
            {
                new(BlocksContext.USER_ID_CLAIM, "user-1"),
                new(BlocksContext.ORGANIZATION_ID_CLAIM, orgId),
                new(BlocksContext.TENANT_ID_CLAIM, TenantId),
            };
            claims.AddRange(roles.Select(role => new Claim(BlocksContext.ROLES_CLAIM, role)));
            claims.AddRange((permissions ?? []).Select(permission => new Claim(BlocksContext.PERMISSION_CLAIM, permission)));

            var token = new JwtSecurityTokenHandler().CreateEncodedJwt(new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity(claims),
                Expires = DateTime.UtcNow.AddHours(1),
                SigningCredentials = new X509SigningCredentials(_cert, SecurityAlgorithms.RsaSha256),
            });

            var httpContext = new DefaultHttpContext();
            httpContext.Request.Headers["Authorization"] = $"Bearer {token}";
            return httpContext.Request;
        }

        private static X509Certificate2 CreateSelfSignedCertificate(string subject)
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
        }
    }
}
