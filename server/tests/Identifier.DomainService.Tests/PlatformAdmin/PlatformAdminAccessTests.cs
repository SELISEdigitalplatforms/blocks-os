using Blocks.Genesis;
using FluentAssertions;
using Identifier.DomainService.PlatformAdmin.Access;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using static Identifier.DomainService.Tests.PlatformAdmin.PlatformAdminTestContext;

namespace Identifier.DomainService.Tests.PlatformAdmin
{
    /// <summary>
    /// Who gets past the platform admin policy. Every row is a caller the console can really produce; only the
    /// impersonated root caller signed by the root tenant may pass.
    /// </summary>
    public class PlatformAdminAccessTests
    {
        private static PlatformAdminAccess NewAccess(Mock<ITenants>? tenants = null) =>
            new((tenants ?? Tenants()).Object, Mock.Of<IDbContextProvider>(), NullLogger<PlatformAdminAccess>.Instance);

        [Fact]
        public void Impersonated_into_the_root_tenant_and_signed_by_it_is_allowed()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);

            NewAccess().Evaluate().Should().Be(PlatformAdminAccessOutcome.Allowed);
        }

        [Fact]
        public void No_context_is_denied()
        {
            BlocksContext.ClearContext();

            NewAccess().Evaluate().Should().Be(PlatformAdminAccessOutcome.NotAuthenticated);
        }

        [Fact]
        public void An_unauthenticated_context_is_denied()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId, isAuthenticated: false);

            NewAccess().Evaluate().Should().Be(PlatformAdminAccessOutcome.NotAuthenticated);
        }

        [Fact]
        public void A_root_token_that_is_not_impersonated_is_denied()
        {
            // Every console user (customers included) signs in to the root tenant; without impersonation their token
            // already names the root, so being in the root tenant alone proves nothing.
            using var _ = new PlatformAdminTestContext(RootTenantId, impersonated: false, roles: ["cloudadmin"]);

            NewAccess().Evaluate().Should().Be(PlatformAdminAccessOutcome.NotImpersonated);
        }

        [Fact]
        public void A_customer_impersonated_into_their_own_project_is_denied_whatever_roles_they_gave_themselves()
        {
            // The bypass the tenant check exists for: an admin of their own project can create a role or permission
            // with the platform admin's name there. Genesis checks permissions in the signing (root) tenant, so only
            // the token's tenant tells this caller apart.
            using var _ = new PlatformAdminTestContext(
                CustomerTenantId, originalTenantId: RootTenantId, roles: ["cloudadmin"], permissions: ["blocks-os::platform-admin::read-tenants"]);

            NewAccess().Evaluate().Should().Be(PlatformAdminAccessOutcome.TenantNotRoot);
        }

        [Fact]
        public void A_root_tenant_token_signed_by_another_tenant_is_denied()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId, originalTenantId: CustomerTenantId);

            NewAccess().Evaluate().Should().Be(PlatformAdminAccessOutcome.SigningTenantNotRoot);
        }

        [Fact]
        public void An_unknown_tenant_is_denied()
        {
            using var _ = new PlatformAdminTestContext("UNKNOWN");

            NewAccess().Evaluate().Should().Be(PlatformAdminAccessOutcome.TenantNotRoot);
        }

        [Theory]
        [InlineData("", RootTenantId)]
        [InlineData(RootTenantId, "")]
        public void A_missing_tenant_is_denied(string tenantId, string originalTenantId)
        {
            using var _ = new PlatformAdminTestContext(tenantId, originalTenantId: originalTenantId);

            NewAccess().Evaluate().Should().Be(PlatformAdminAccessOutcome.NoTenant);
        }

        [Fact]
        public void A_failing_tenant_lookup_is_never_read_as_root()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var tenants = new Mock<ITenants>();
            tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Throws(new InvalidOperationException("db down"));

            NewAccess(tenants).Evaluate().Should().Be(PlatformAdminAccessOutcome.TenantLookupFailed);
        }

        [Fact]
        public async Task HasPermission_is_false_without_querying_when_the_caller_is_not_a_platform_admin()
        {
            using var _ = new PlatformAdminTestContext(CustomerTenantId, originalTenantId: RootTenantId, roles: ["cloudadmin"]);
            var db = new Mock<IDbContextProvider>(MockBehavior.Strict);
            var access = new PlatformAdminAccess(Tenants().Object, db.Object, NullLogger<PlatformAdminAccess>.Instance);

            (await access.HasPermissionAsync("blocks-os::platform-admin::read-tenants")).Should().BeFalse();
        }

        [Fact]
        public async Task Handler_succeeds_only_for_an_allowed_caller()
        {
            using (new PlatformAdminTestContext(RootTenantId))
            {
                (await RunHandlerAsync()).Should().BeTrue();
            }

            using (new PlatformAdminTestContext(CustomerTenantId, originalTenantId: RootTenantId, roles: ["cloudadmin"]))
            {
                (await RunHandlerAsync()).Should().BeFalse();
            }
        }

        private static async Task<bool> RunHandlerAsync()
        {
            var requirement = new PlatformAdminRequirement();
            var context = new AuthorizationHandlerContext([requirement], new System.Security.Claims.ClaimsPrincipal(), null);
            var handler = new PlatformAdminAuthorizationHandler(NewAccess(), NullLogger<PlatformAdminAuthorizationHandler>.Instance);

            await handler.HandleAsync(context);

            return context.HasSucceeded;
        }
    }
}
