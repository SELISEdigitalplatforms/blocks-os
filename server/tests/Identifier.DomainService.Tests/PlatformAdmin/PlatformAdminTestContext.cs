using Blocks.Genesis;
using Moq;

namespace Identifier.DomainService.Tests.PlatformAdmin
{
    /// <summary>
    /// The ambient <see cref="BlocksContext"/> of a platform admin test, with roles and permissions (which
    /// <c>BlocksTestContext</c> does not take). Dispose clears it.
    /// </summary>
    internal sealed class PlatformAdminTestContext : IDisposable
    {
        public const string RootTenantId = "ROOT0000000000000000000000000001";
        public const string CustomerTenantId = "CUST0000000000000000000000000001";

        public PlatformAdminTestContext(
            string tenantId,
            string? originalTenantId = null,
            bool impersonated = true,
            bool isAuthenticated = true,
            IEnumerable<string>? roles = null,
            IEnumerable<string>? permissions = null,
            string organizationId = "default")
        {
            BlocksContext.SetContext(BlocksContext.Create(
                tenantId: tenantId,
                roles: roles?.ToList() ?? [],
                userId: "user-1",
                isAuthenticated: isAuthenticated,
                requestUri: "https://console.blocks.com/test",
                organizationId: organizationId,
                expireOn: DateTime.UtcNow.AddHours(1),
                email: "admin@blocks.com",
                permissions: permissions?.ToList() ?? [],
                userName: "admin@blocks.com",
                phoneNumber: "0000000000",
                displayName: "Test Admin",
                oauthToken: string.Empty,
                originalTenantId: originalTenantId ?? tenantId,
                impersonated: impersonated));
        }

        /// <summary>Tenants where only <see cref="RootTenantId"/> is flagged root; any other id is a customer tenant.</summary>
        public static Mock<ITenants> Tenants()
        {
            var tenants = new Mock<ITenants>();
            tenants.Setup(t => t.GetTenantByID(It.IsAny<string>()))
                .Returns((string id) => id switch
                {
                    RootTenantId => NewTenant(id, isRoot: true),
                    CustomerTenantId => NewTenant(id, isRoot: false),
                    _ => null,
                });
            return tenants;
        }

        private static Tenant NewTenant(string id, bool isRoot) => new()
        {
            TenantId = id,
            IsRootTenant = isRoot,
            DbConnectionString = "mongodb://x",
            JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "p" },
        };

        public void Dispose() => BlocksContext.ClearContext();
    }
}
